using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// Webcam-Backend für die Entwicklung ohne DSLR, über "v4l2-ctl" (Paket v4l-utils). Nur
/// MJPEG-fähige Geräte, da der Worker JPEG erwartet und nicht selbst transkodiert.
/// ISO/Verschlusszeit/Blende usw. werden nicht unterstützt. "Port" ist der Gerätepfad.
/// </summary>
public sealed class V4l2Cli : ICameraCli
{
    private const string Binary = "v4l2-ctl";

    // Der Treiber wählt jeweils die nächstliegende Auflösung, die die Webcam anbietet.
    // LiveView bewusst klein: über usbipd/WSL reicht die USB-Bandbreite sonst oft nicht.
    private const string LiveViewFormat = "width=640,height=480,pixelformat=MJPG";
    private const string CaptureFormat = "width=1920,height=1080,pixelformat=MJPG";

    // Die ersten Frames sind meist dunkel, bis die Belichtungsautomatik eingeregelt ist.
    private const int CaptureSkipFrames = 10;

    private readonly RingLogger _log;

    public V4l2Cli(RingLogger log)
    {
        _log = log;
        _log.Info("Camera backend: v4l2 (webcam, development only)");
    }

    public async Task<List<GphotoDevice>> AutoDetectAsync(CancellationToken ct)
    {
        var list = new List<GphotoDevice>();
        const string sysfs = "/sys/class/video4linux";
        if (!Directory.Exists(sysfs)) return list;

        var nodes = Directory.GetDirectories(sysfs, "video*")
            .Select(d => Path.GetFileName(d))
            .OrderBy(n => int.TryParse(n.Substring("video".Length), out var i) ? i : int.MaxValue);

        foreach (var node in nodes)
        {
            var port = "/dev/" + node;

            // Metadaten- und IR-Knoten derselben Webcam bieten kein MJPEG an.
            var formats = await RunAsync(new[] { "-d", port, "--list-formats" }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (!formats.Ok || !formats.StdOut.Contains("MJPG"))
                continue;

            string name;
            try { name = File.ReadAllText(Path.Combine(sysfs, node, "name")).Trim(); }
            catch { name = node; }

            list.Add(new GphotoDevice { Model = name, Port = port });
        }

        return list;
    }

    public Task<string?> GetSummarySerialAsync(string port, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<GphotoConfigValue?> GetConfigAsync(string port, string configName, CancellationToken ct) =>
        Task.FromResult<GphotoConfigValue?>(null);

    public Task<GphotoResult> SetConfigAsync(string port, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        if (values.Count == 0)
            return Task.FromResult(new GphotoResult());

        var message = "v4l2 backend does not support camera settings: " + string.Join(", ", values.Keys);
        _log.Warn(message);
        return Task.FromResult(new GphotoResult { ExitCode = 1, StdErr = message });
    }

    public async Task<GphotoResult> CaptureImageAndDownloadAsync(string port, string targetFile, TimeSpan timeout, CancellationToken ct)
    {
        try { File.Delete(targetFile); } catch { }

        var result = await RunAsync(new[]
        {
            "-d", port,
            "--set-fmt-video=" + CaptureFormat,
            "--stream-mmap",
            "--stream-skip=" + CaptureSkipFrames,
            "--stream-count=1",
            "--stream-to=" + targetFile
        }, timeout, ct).ConfigureAwait(false);

        // v4l2-ctl endet auch bei fehlgeschlagenem Streaming teils mit Exit-Code 0.
        if (result.Ok && (!File.Exists(targetFile) || new FileInfo(targetFile).Length == 0))
            result.ExitCode = 1;

        return result;
    }

    public Process StartLiveStream(string port)
    {
        var process = Start(new[] { "-d", port, "--set-fmt-video=" + LiveViewFormat, "--stream-mmap", "--stream-to=-" });

        // stderr leeren, sonst blockiert v4l2-ctl, sobald die Pipe mit Fortschrittsmeldungen voll ist.
        process.ErrorDataReceived += (_, __) => { };
        process.BeginErrorReadLine();
        return process;
    }

    public async Task<(bool Ok, byte[] Data, string StdErr, int ExitCode)> CapturePreviewAsync(string port, CancellationToken ct)
    {
        using var process = Start(new[] { "-d", port, "--set-fmt-video=" + LiveViewFormat, "--stream-mmap", "--stream-count=1", "--stream-to=-" });
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);
        using var data = new MemoryStream();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await process.StandardOutput.BaseStream.CopyToAsync(data, linked.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            var stdErr = await stdErrTask.ConfigureAwait(false);
            return (process.ExitCode == 0, data.ToArray(), stdErr, process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return (false, Array.Empty<byte>(), "v4l2-ctl preview timed out", -1);
        }
    }

    private static Process Start(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Binary,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        var bundle = Path.Combine(AppContext.BaseDirectory, "v4l-utils");
        var bundledBinary = Path.Combine(bundle, "bin", Binary);
        if (File.Exists(bundledBinary))
        {
            psi.FileName = bundledBinary;
            var libraryDir = Path.Combine(bundle, "lib");
            psi.Environment.TryGetValue("LD_LIBRARY_PATH", out var inheritedLibraryPath);
            psi.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(inheritedLibraryPath)
                ? libraryDir
                : libraryDir + Path.PathSeparator + inheritedLibraryPath;
        }

        foreach (var a in args)
            psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi };
        p.Start();
        return p;
    }

    private async Task<GphotoResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        using var process = Start(args);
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
            result.ExitCode = -1;
            try { process.Kill(entireProcessTree: true); } catch { }
        }

        try { result.StdOut = await stdOutTask.ConfigureAwait(false); } catch { }
        try { result.StdErr = await stdErrTask.ConfigureAwait(false); } catch { }

        if (!result.Ok)
            _log.Warn($"{Binary} {string.Join(" ", args)} -> exit={result.ExitCode} timedOut={result.TimedOut} stderr={result.StdErr.Trim()}");

        return result;
    }
}
