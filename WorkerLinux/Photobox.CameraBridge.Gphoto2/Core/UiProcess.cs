using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>Startet die Qt-Oberfläche "camera-ui" neben dem Worker und reicht ihr das Log durch.</summary>
public sealed class UiProcess : IDisposable
{
    private readonly Process _process;
    private readonly RingLogger? _log;
    private readonly BlockingCollection<string>? _lines;

    private UiProcess(Process process, RingLogger? log)
    {
        _process = process;
        _log = log;
        if (log == null) return;

        // Entkoppelt, damit eine hängende UI das Loggen nie blockiert.
        _lines = new BlockingCollection<string>(boundedCapacity: 1000);
        log.LineAppended += Forward;
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var line in _lines.GetConsumingEnumerable())
                    _process.StandardInput.WriteLine(line);
            }
            catch { }
        }, TaskCreationOptions.LongRunning);
    }

    public Task<int> WaitForExitAsync() =>
        _process.WaitForExitAsync().ContinueWith(_ => _process.ExitCode, TaskScheduler.Default);

    public static bool HasDisplay =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public static UiProcess? TryStart(string pipeName, RingLogger? log, RingLogger diagnostics)
    {
        var binary = Path.Combine(AppContext.BaseDirectory, "camera-ui");
        if (!File.Exists(binary))
        {
            diagnostics.Warn("UI nicht gestartet: " + binary + " fehlt.");
            return null;
        }

        var psi = new ProcessStartInfo { FileName = binary, UseShellExecute = false, RedirectStandardInput = log != null };
        psi.ArgumentList.Add("--pipe");
        // Entspricht dem Socket-Pfad, den .NET für NamedPipeServerStream verwendet.
        psi.ArgumentList.Add(Path.IsPathRooted(pipeName) ? pipeName : Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipeName));
        if (log != null) psi.ArgumentList.Add("--log-stdin");

        ApplyQtPaths(psi, diagnostics);

        try
        {
            var process = Process.Start(psi);
            return process == null ? null : new UiProcess(process, log);
        }
        catch (Exception ex)
        {
            diagnostics.Warn("UI nicht gestartet: " + ex.Message);
            return null;
        }
    }

    // Ohne camera-ui.json oder bei fehlenden Ordnern gilt das Qt des Systems.
    private static void ApplyQtPaths(ProcessStartInfo psi, RingLogger log)
    {
        var configFile = Path.Combine(AppContext.BaseDirectory, "camera-ui.json");
        if (!File.Exists(configFile)) return;

        try
        {
            using var config = JsonDocument.Parse(File.ReadAllText(configFile));

            string? Resolve(string key)
            {
                if (!config.RootElement.TryGetProperty(key, out var value)) return null;
                var path = value.GetString();
                if (string.IsNullOrWhiteSpace(path)) return null;
                var full = Path.GetFullPath(path, AppContext.BaseDirectory);
                if (Directory.Exists(full)) return full;
                log.Warn($"camera-ui.json: {key} nicht gefunden ({full}), verwende Qt des Systems.");
                return null;
            }

            var libraries = Resolve("qtLibDir");
            var plugins = Resolve("qtPluginDir");
            if (libraries == null || plugins == null) return;

            psi.Environment.TryGetValue("LD_LIBRARY_PATH", out var inherited);
            psi.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(inherited)
                ? libraries
                : libraries + Path.PathSeparator + inherited;
            psi.Environment["QT_PLUGIN_PATH"] = plugins;
        }
        catch (Exception ex)
        {
            log.Warn("camera-ui.json konnte nicht gelesen werden: " + ex.Message);
        }
    }

    private void Forward(string line)
    {
        try { _lines?.TryAdd(line); } catch { }
    }

    public void Dispose()
    {
        if (_log != null) _log.LineAppended -= Forward;
        try { _lines?.CompleteAdding(); } catch { }
        try { if (!_process.HasExited) _process.Kill(); } catch { }
    }
}
