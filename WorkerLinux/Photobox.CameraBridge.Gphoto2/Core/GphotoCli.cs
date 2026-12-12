using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

public sealed class GphotoDevice
{
    public string Model { get; set; } = "";
    public string Port { get; set; } = "";
}

public sealed class GphotoConfigValue
{
    public string? Label { get; set; }
    public string? Type { get; set; }
    public string? Current { get; set; }
    public List<string> Choices { get; set; } = new List<string>();
}

public sealed class GphotoResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public bool TimedOut { get; set; }

    public bool Ok => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Dünner Prozess-Wrapper um die gphoto2-CLI. Ausschließlich ProcessStartInfo + ArgumentList
/// (Pflichtvorgabe, siehe WorkerLinux/AGENTS.md und Worker/Convert_toLinux_Worker.md) - nie
/// zusammengesetzte Shell-Befehlsstrings, nie ungeprüfte Nutzerwerte direkt interpoliert.
/// </summary>
public sealed class GphotoCli : ICameraCli
{
    private readonly string _binary;
    private readonly RingLogger _log;

    public GphotoCli(string binary, RingLogger log)
    {
        _binary = string.IsNullOrWhiteSpace(binary) ? "gphoto2" : binary;
        _log = log;
    }

    // -----------------------------------------------------------------------------------
    // Low-level process execution
    // -----------------------------------------------------------------------------------

    private Process StartProcess(IReadOnlyList<string> args, bool redirectStdOut)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _binary,
            RedirectStandardOutput = redirectStdOut,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        var bundle = Path.Combine(AppContext.BaseDirectory, "gphoto2");
        var bundledBinary = Path.Combine(bundle, "bin", "gphoto2");
        if (_binary == "gphoto2" && File.Exists(bundledBinary))
        {
            psi.FileName = bundledBinary;
            var libraryDir = Path.Combine(bundle, "lib");
            psi.Environment.TryGetValue("LD_LIBRARY_PATH", out var inheritedLibraryPath);
            psi.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(inheritedLibraryPath)
                ? libraryDir
                : libraryDir + Path.PathSeparator + inheritedLibraryPath;
            psi.Environment["CAMLIBS"] = Path.Combine(bundle, "camlibs");
            psi.Environment["IOLIBS"] = Path.Combine(bundle, "iolibs");
        }

        foreach (var a in args)
            psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = false };
        p.Start();
        return p;
    }

    /// <summary>Text-mode run: waits for exit, captures stdout/stderr as text. Kills the process on timeout/cancellation.</summary>
    public async Task<GphotoResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        _log.Info("gphoto2 " + string.Join(" ", args));

        using var process = StartProcess(args, redirectStdOut: true);

        var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        var result = new GphotoResult();

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            result.ExitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            result.TimedOut = !ct.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch { }
        }

        try { result.StdOut = await stdOutTask.ConfigureAwait(false); } catch { }
        try { result.StdErr = await stdErrTask.ConfigureAwait(false); } catch { }

        if (!result.Ok)
            _log.Warn($"gphoto2 {string.Join(" ", args)} -> exit={result.ExitCode} timedOut={result.TimedOut} stderr={Truncate(result.StdErr)}");

        return result;
    }

    /// <summary>Binary-mode run (e.g. a single preview capture to stdout): reads raw bytes from stdout until process exit.</summary>
    public async Task<(bool Ok, byte[] Data, string StdErr, int ExitCode)> RunBinaryAsync(
        IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        using var process = StartProcess(args, redirectStdOut: true);

        var stdErrTask = process.StandardError.ReadToEndAsync(ct);

        using var ms = new MemoryStream();
        var copyTask = process.StandardOutput.BaseStream.CopyToAsync(ms, ct);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);

        int exitCode;
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch { }
            exitCode = -1;
        }

        try { await copyTask.ConfigureAwait(false); } catch { }

        string stdErr = "";
        try { stdErr = await stdErrTask.ConfigureAwait(false); } catch { }

        return (exitCode == 0 && !timedOut, ms.ToArray(), stdErr, exitCode);
    }

    /// <summary>Starts a long-running process (e.g. --capture-movie --stdout) for streaming reads. Caller owns lifecycle (Kill/Dispose).</summary>
    public Process StartLongRunning(IReadOnlyList<string> args)
    {
        _log.Info("gphoto2 (long-running) " + string.Join(" ", args));
        return StartProcess(args, redirectStdOut: true);
    }

    public Process StartLiveStream(string port) =>
        StartLongRunning(new[] { "--port", port, "--capture-movie", "--stdout" });

    public Task<(bool Ok, byte[] Data, string StdErr, int ExitCode)> CapturePreviewAsync(string port, CancellationToken ct) =>
        RunBinaryAsync(new[] { "--port", port, "--capture-preview", "--filename", "-" }, TimeSpan.FromSeconds(10), ct);

    private static string Truncate(string s, int max = 300) =>
        string.IsNullOrEmpty(s) ? s : (s.Length <= max ? s : s.Substring(0, max) + "...");

    // -----------------------------------------------------------------------------------
    // Busy / error classification
    // -----------------------------------------------------------------------------------

    public static bool LooksLikeBusy(string? stderrOrMessage)
    {
        if (string.IsNullOrWhiteSpace(stderrOrMessage)) return false;
        var s = stderrOrMessage;
        return Contains(s, "Could not claim the usb device")
            || Contains(s, "Device busy")
            || Contains(s, "is busy")
            || Contains(s, "resource busy")
            || Contains(s, "-53")
            || Contains(s, "PTP I/O error")
            || Contains(s, "Lock");
    }

    private static bool Contains(string haystack, string needle) =>
        haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    // -----------------------------------------------------------------------------------
    // High-level helpers
    // -----------------------------------------------------------------------------------

    public async Task<List<GphotoDevice>> AutoDetectAsync(CancellationToken ct)
    {
        var res = await RunAsync(new[] { "--auto-detect" }, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var list = new List<GphotoDevice>();
        if (!res.Ok) return list;

        // Typical output:
        // Model                          Port
        // ----------------------------------------------------------
        // Nikon DSC D3300                usb:001,006
        using var reader = new StringReader(res.StdOut);
        string? line;
        bool headerSeen = false;
        while ((line = reader.ReadLine()) != null)
        {
            if (!headerSeen)
            {
                if (line.TrimStart().StartsWith("Model", StringComparison.OrdinalIgnoreCase))
                    headerSeen = true;
                continue;
            }

            if (line.TrimStart().StartsWith("---"))
                continue;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            // Port is the last whitespace-separated token, model is everything before it.
            var trimmed = line.TrimEnd();
            var lastSpace = trimmed.LastIndexOf("  ", StringComparison.Ordinal);
            if (lastSpace < 0)
            {
                lastSpace = trimmed.LastIndexOf(' ');
                if (lastSpace < 0) continue;
            }

            var model = trimmed.Substring(0, lastSpace).Trim();
            var port = trimmed.Substring(lastSpace).Trim();
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(port))
                continue;

            list.Add(new GphotoDevice { Model = model, Port = port });
        }

        return list;
    }

    public async Task<string?> GetSummarySerialAsync(string port, CancellationToken ct)
    {
        var res = await RunAsync(new[] { "--port", port, "--summary" }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        if (!res.Ok) return null;

        foreach (var line in res.StdOut.Split('\n'))
        {
            var t = line.Trim();
            var idx = t.IndexOf("Serial Number", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;

            var colon = t.IndexOf(':', idx);
            if (colon < 0) continue;

            var value = t.Substring(colon + 1).Trim();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    public async Task<GphotoConfigValue?> GetConfigAsync(string port, string configName, CancellationToken ct)
    {
        var res = await RunAsync(new[] { "--port", port, "--get-config", configName }, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        if (!res.Ok) return null;

        return ParseConfigOutput(res.StdOut);
    }

    internal static GphotoConfigValue ParseConfigOutput(string stdOut)
    {
        var cfg = new GphotoConfigValue();
        foreach (var raw in stdOut.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith("Label:", StringComparison.OrdinalIgnoreCase))
                cfg.Label = line.Substring("Label:".Length).Trim();
            else if (line.StartsWith("Type:", StringComparison.OrdinalIgnoreCase))
                cfg.Type = line.Substring("Type:".Length).Trim();
            else if (line.StartsWith("Current:", StringComparison.OrdinalIgnoreCase))
                cfg.Current = line.Substring("Current:".Length).Trim();
            else if (line.TrimStart().StartsWith("Choice:", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line.TrimStart().Substring("Choice:".Length).Trim();
                var firstSpace = rest.IndexOf(' ');
                var value = firstSpace >= 0 ? rest.Substring(firstSpace + 1).Trim() : rest;
                if (!string.IsNullOrWhiteSpace(value))
                    cfg.Choices.Add(value);
            }
        }
        return cfg;
    }

    /// <summary>
    /// Setzt mehrere Konfigurationswerte in einem Aufruf (siehe plan.md §3: "Mehrere Settings
    /// in einem Aufruf kombinierbar").
    /// </summary>
    public async Task<GphotoResult> SetConfigAsync(string port, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var args = new List<string> { "--port", port };
        foreach (var kv in values)
        {
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            args.Add("--set-config");
            args.Add($"{kv.Key}={kv.Value}");
        }

        if (args.Count == 2)
            return new GphotoResult { ExitCode = 0, StdOut = "", StdErr = "" }; // nothing to set

        return await RunAsync(args, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
    }

    public async Task<GphotoResult> CaptureImageAndDownloadAsync(string port, string targetFile, TimeSpan timeout, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        return await RunAsync(new[]
        {
            "--port", port,
            "--capture-image-and-download",
            "--filename", targetFile,
            "--force-overwrite"
        }, timeout, ct).ConfigureAwait(false);
    }
}
