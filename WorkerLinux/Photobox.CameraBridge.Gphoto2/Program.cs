using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Photobox.CameraBridge.Gphoto2.Core;
using Photobox.CameraBridge.Gphoto2.Ipc;
using Shared = Photobox.Bridge.Shared;

namespace Photobox.CameraBridge.Gphoto2;

/// <summary>
/// Einstiegspunkt des Linux-CameraWorker. Äquivalent zu
/// Worker/Photobox.CameraBridge/Program.cs. Die Oberfläche ist ein eigener Qt-Prozess (ui/),
/// der über die IPC-Pipe arbeitet; "--headless" unterdrückt sie.
/// </summary>
internal static class Program
{
    // Muss dem durch LauncherLinux erzeugten Bridge.PipeName entsprechen.
    private const string DefaultPipeName = "Photobox.CameraBridge.CommandPipe";
    private static async Task<int> Main(string[] args)
    {
        string? logPath = null;
        bool logEnabled = false;

        try
        {
            var logEq = args?.FirstOrDefault(a => a != null && a.StartsWith("--log=", StringComparison.OrdinalIgnoreCase));
            if (logEq != null)
            {
                logEnabled = true;
                logPath = logEq.Substring("--log=".Length).Trim().Trim('"');
            }

            if (args?.Any(a => string.Equals(a, "--log", StringComparison.OrdinalIgnoreCase)) == true)
                logEnabled = true;

            if (logEnabled && string.IsNullOrWhiteSpace(logPath))
            {
                logPath = Path.Combine(AppContext.BaseDirectory, "CameraWorker.log");
            }
            else if (logEnabled && !string.IsNullOrWhiteSpace(logPath) && !Path.IsPathRooted(logPath))
            {
                logPath = Path.Combine(AppContext.BaseDirectory, logPath);
            }

            args = (args ?? Array.Empty<string>())
                .Where(a => !string.Equals(a, "--log", StringComparison.OrdinalIgnoreCase))
                .Where(a => !(a != null && a.StartsWith("--log=", StringComparison.OrdinalIgnoreCase)))
                .ToArray();
        }
        catch { /* best effort */ }

        var logger = new RingLogger(capacity: 5000);
        logger.LineAppended += line => { try { Console.WriteLine(line); } catch { } };

        FileLogSink? fileSink = null;

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            try
            {
                var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString());
                logger.Error("Unhandled exception (AppDomain)", ex);
            }
            catch { }
        };

        try
        {
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                try { logger.Error("Unobserved task exception", e.Exception); } catch { }
                try { e.SetObserved(); } catch { }
            };
        }
        catch { }

        if (TryParseDebugCli(args, out var debugCli))
        {
            if (logEnabled)
            {
                try { fileSink = new FileLogSink(logger, logPath!); logger.Info("File logging enabled: " + logPath); }
                catch (Exception ex) { logger.Warn("Failed to enable file logging: " + ex.Message); }
            }

            try
            {
                return await RunDebugCliAsync(debugCli!, logger).ConfigureAwait(false);
            }
            finally
            {
                try { fileSink?.Dispose(); } catch { }
            }
        }

        // "CameraWorker ui": nur die Oberfläche öffnen, für einen bereits laufenden (headless) Worker.
        if (args?.Any(a => string.Equals(a, "ui", StringComparison.OrdinalIgnoreCase)) == true)
            return await RunUiOnlyAsync(logger).ConfigureAwait(false);

        var opts = StartupOptions.Parse(args, logger);

        Mutex? oneInstanceMutex = null;
        bool oneInstanceMutexOwned = false;

        try
        {
            if (opts.OneInstance)
                oneInstanceMutex = EnsureSingleInstance(logger, out oneInstanceMutexOwned);

            if (logEnabled)
            {
                try { fileSink = new FileLogSink(logger, logPath!); logger.Info("File logging enabled: " + logPath); }
                catch (Exception ex) { logger.Warn("Failed to enable file logging: " + ex.Message); }
            }

            var settings = AppSettingsLoader.LoadOrDefault(AppContext.BaseDirectory, logger);

            if (opts.LiveViewFps.HasValue)
            {
                settings.LiveViewFps = opts.LiveViewFps.Value;
                logger.Info("Startup FPS override: " + opts.LiveViewFps.Value);
            }

            var pipeName = NormalizePipeName(ReadPipeNameFromAppSettingsJson(AppContext.BaseDirectory) ?? settings.PipeName)
                ?? DefaultPipeName;
            using var pipeLease = TryReservePipe(pipeName, logger);
            if (pipeLease == null)
                return 1;

            var cameraHost = new GphotoCameraHost(logger, settings);

            var watchdog = new GphotoUsbWatchdog(cameraHost, logger) { Enabled = true };
            watchdog.SetLiveViewDesired(opts.AutoStartLiveView);
            watchdog.Start();

            var ipcWorker = new BridgeWorkerAdapter(cameraHost, watchdog, settings);

            logger.Info("IPC: using pipe name: " + pipeName);

            UiProcess? ui = null;
            var shutdownSignal = new TaskCompletionSource();
            int shutdownDone = 0;
            BridgeIpcServer? ipc = null;

            void ShutdownOnce()
            {
                if (Interlocked.Exchange(ref shutdownDone, 1) == 1) return;

                try { Interlocked.Exchange(ref ui, null)?.Dispose(); } catch { } // UI schließen
                try { ipc?.Dispose(); } catch { }           // 0) IPC stoppen
                try { watchdog.Dispose(); } catch { }        // 1) Watchdog stoppen
                try { cameraHost.StopLiveView(); } catch { } // 2) LiveView stoppen
                try { cameraHost.Dispose(); } catch { }      // 3) Kamera freigeben

                shutdownSignal.TrySetResult();
            }

            ipc = new BridgeIpcServer(ipcWorker, pipeName: pipeName, log: s => logger.Info(s), onShutdown: ShutdownOnce);
            ipc.Start();

            // ONE_WORKER_RESTART (Circuit Breaker, siehe CAMERA_RECOVERY_CIRCUIT_BREAKER.md):
            // derselbe geordnete Shutdown-Pfad wie beim IPC-Kommando "worker.shutdown". Der
            // ApiServer erkennt die danach verschwundene Pipe und startet den Worker über seine
            // bereits vorhandene Supervisor-Logik neu - kein Self-Restart im Prozess nötig.
            watchdog.RequestWorkerRestart = ShutdownOnce;

            AppDomain.CurrentDomain.ProcessExit += (_, __) => ShutdownOnce();

            try
            {
                PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; ShutdownOnce(); });
                PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx => { ctx.Cancel = true; ShutdownOnce(); });
            }
            catch (Exception ex)
            {
                logger.Warn("Failed to register POSIX signal handlers: " + ex.Message);
            }

            if (!opts.Headless && UiProcess.HasDisplay)
                ui = UiProcess.TryStart(pipeName, logger, logger);

            if (ui is not { } startedUi)
            {
                logger.Info("Starting in HEADLESS mode (Worker IPC enabled).");
            }
            else
            {
                logger.Info("Starting with UI (Worker IPC enabled).");

                _ = startedUi.WaitForExitAsync().ContinueWith(exit =>
                {
                    Interlocked.Exchange(ref ui, null)?.Dispose();
                    if (exit.Result == 0) logger.Info("UI geschlossen, Worker läuft headless weiter.");
                    else logger.Warn($"UI beendet mit Exit-Code {exit.Result}, Worker läuft headless weiter.");
                }, TaskScheduler.Default);
            }

            StartWorkerStartupSequence(cameraHost, watchdog, opts, logger);

            await shutdownSignal.Task.ConfigureAwait(false);
            return 0;
        }
        finally
        {
            try { fileSink?.Dispose(); } catch { }

            try
            {
                if (oneInstanceMutexOwned)
                    oneInstanceMutex?.ReleaseMutex();
            }
            catch { }

            try { oneInstanceMutex?.Dispose(); } catch { }
        }
    }

    private static FileStream? TryReservePipe(string pipeName, RingLogger log)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pipeName)));
        var lockPath = Path.Combine(Path.GetTempPath(), $"Photobox.CameraBridge.Pipe.{hash}.lock");

        try
        {
            // Ein zweiter .NET-Listener kann den Unix-Socket-Pfad neu belegen.
            // Die Sperrdatei bleibt liegen, damit alle Prozesse denselben Inode sperren.
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            log.Error($"IPC: pipe '{pipeName}' could not be reserved", ex);
            return null;
        }
    }

    private static async Task<int> RunUiOnlyAsync(RingLogger logger)
    {
        var settings = AppSettingsLoader.LoadOrDefault(AppContext.BaseDirectory, logger);
        var pipeName = NormalizePipeName(ReadPipeNameFromAppSettingsJson(AppContext.BaseDirectory) ?? settings.PipeName)
            ?? DefaultPipeName;

        using var ui = UiProcess.TryStart(pipeName, log: null, diagnostics: logger);
        return ui == null ? 1 : await ui.WaitForExitAsync().ConfigureAwait(false);
    }

    private static void StartWorkerStartupSequence(GphotoCameraHost host, GphotoUsbWatchdog watchdog, StartupOptions opts, RingLogger log)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var wdOld = watchdog.Enabled;
                watchdog.Enabled = false;

                try
                {
                    if (opts.AutoRefresh)
                    {
                        log.Info("AutoRefresh enabled -> Refreshing cameras...");
                        var refreshTask = host.RefreshAsync();
                        var winner = await Task.WhenAny(refreshTask, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
                        if (winner != refreshTask)
                        {
                            log.Warn("Camera refresh timed out after 10s — USB device may be unresponsive. Waiting 20s for camera to recover...");
                            await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                            log.Info("Retrying camera refresh after cooldown...");

                            try
                            {
                                var retryTask = host.RefreshAsync();
                                var retryWinner = await Task.WhenAny(retryTask, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
                                if (retryWinner != retryTask)
                                    log.Warn("Camera refresh retry also timed out after 10s — giving up, watchdog will keep trying.");
                            }
                            catch { }
                        }
                    }

                    if (opts.AutoSelectCamera)
                    {
                        if (!string.IsNullOrWhiteSpace(opts.AutoSelectCameraSerial))
                        {
                            var ok = await host.SelectCameraBySerialAsync(opts.AutoSelectCameraSerial).ConfigureAwait(false);
                            log.Info("AutoSelect by serial '" + opts.AutoSelectCameraSerial + "' -> " + ok);
                        }
                        else
                        {
                            var list = host.GetCameraList();
                            if (list.Count > 0)
                            {
                                var sel = opts.AutoSelectCameraId ?? 0;
                                if (sel < 0 || sel >= list.Count) sel = 0;
                                await host.SelectCameraAsync(sel).ConfigureAwait(false);
                                log.Info("AutoSelect enabled -> Selected camera #" + sel);
                            }
                            else
                            {
                                log.Warn("AutoSelect enabled but no cameras found.");
                            }
                        }
                    }

                    if (opts.AutoStartLiveView)
                    {
                        host.StartLiveView();
                        log.Info("AutoLiveView enabled -> LiveView started.");
                    }
                }
                finally
                {
                    watchdog.Enabled = wdOld;
                }
            }
            catch (Exception ex)
            {
                try { log.Error("Startup sequence failed", ex); } catch { }
            }
        });
    }

    // -----------------------------------------------------------------------------------
    // Debug CLI: "capture-default" / "capture-user" (Parität zum Windows-Original)
    // -----------------------------------------------------------------------------------

    private sealed class DebugCliOptions
    {
        public string Command { get; set; } = string.Empty;
        public string? FileName { get; set; }
        public string? Path { get; set; }
        public bool Overwrite { get; set; }
        public bool ResetAfterShoot { get; set; } = true;
        public string? Iso { get; set; }
        public string? Shutter { get; set; }
        public string? WhiteBalance { get; set; }
        public string? Aperture { get; set; }
        public double? Exposure { get; set; }
        public int? CameraId { get; set; }
        public string? Serial { get; set; }
        public bool RefreshFirst { get; set; } = true;
    }

    private static bool TryParseDebugCli(string[] args, out DebugCliOptions? options)
    {
        options = null;
        args = args ?? Array.Empty<string>();

        var command = args.FirstOrDefault(a =>
            string.Equals(a, "capture-default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "capture-user", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--debug-capture-default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--debug-capture-user", StringComparison.OrdinalIgnoreCase));

        if (command == null) return false;

        var isDefault =
            string.Equals(command, "capture-default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(command, "--debug-capture-default", StringComparison.OrdinalIgnoreCase);

        options = new DebugCliOptions
        {
            Command = isDefault ? "capture-default" : "capture-user",
            FileName = GetArgValue(args, "--file", "-f"),
            Path = GetArgValue(args, "--path"),
            Overwrite = HasArg(args, "--overwrite"),
            ResetAfterShoot = GetBoolArg(args, defaultValue: true, "--reset-after"),
            Iso = GetArgValue(args, "--iso"),
            Shutter = GetArgValue(args, "--shutter"),
            WhiteBalance = GetArgValue(args, "--wb", "--whitebalance", "--white-balance"),
            Aperture = GetArgValue(args, "--aperture"),
            Exposure = GetDoubleArg(args, "--exposure"),
            CameraId = GetIntArg(args, "--camera", "--select"),
            Serial = GetArgValue(args, "--serial"),
            RefreshFirst = !HasArg(args, "--skip-refresh", "--no-refresh")
        };

        return true;
    }

    private static async Task<int> RunDebugCliAsync(DebugCliOptions options, RingLogger logger)
    {
        void Say(string message)
        {
            try { Console.WriteLine(message); } catch { }
            try { logger.Info("[debug-cli] " + message); } catch { }
        }

        try
        {
            var baseDir = AppContext.BaseDirectory;
            var settings = AppSettingsLoader.LoadOrDefault(baseDir, logger);

            using var cameraHost = new GphotoCameraHost(logger, settings);
            var adapter = new BridgeWorkerAdapter(cameraHost, watchdog: null, settings: settings);

            if (options.RefreshFirst)
            {
                Say("Refreshing cameras...");
                await cameraHost.RefreshAsync().ConfigureAwait(false);
            }

            var cameras = cameraHost.GetCameraList();
            Say("Found cameras: " + cameras.Count);
            foreach (var cam in cameras)
                Say($"  [{cam.Id}] {cam.DisplayName} | {cam.Manufacturer} {cam.Model} | Serial={cam.Serial} | Port={cam.Port}");

            if (cameras.Count == 0)
            {
                Say("No cameras found.");
                return 2;
            }

            bool selected;
            if (!string.IsNullOrWhiteSpace(options.Serial))
            {
                Say("Selecting camera by serial: " + options.Serial);
                selected = await cameraHost.SelectCameraBySerialAsync(options.Serial).ConfigureAwait(false);
            }
            else if (options.CameraId.HasValue)
            {
                Say("Selecting camera by id: " + options.CameraId.Value);
                selected = await cameraHost.SelectCameraAsync(options.CameraId.Value).ConfigureAwait(false);
            }
            else
            {
                Say("Selecting first camera (id 0).");
                selected = await cameraHost.SelectCameraAsync(0).ConfigureAwait(false);
            }

            if (!selected)
            {
                Say("Camera selection failed.");
                return 3;
            }

            var selectedId = cameraHost.GetSelectedCameraId();
            var selectedCam = selectedId.HasValue
                ? cameraHost.GetCameraList().FirstOrDefault(x => x.Id == selectedId.Value)
                : null;

            if (selectedCam != null)
                Say($"Selected camera: [{selectedCam.Id}] {selectedCam.DisplayName} | Serial={selectedCam.Serial}");

            var request = new Shared.CaptureRequestDto
            {
                Mode = "file",
                FileName = options.FileName,
                Path = options.Path,
                Overwrite = options.Overwrite,
                ApplySettings = string.Equals(options.Command, "capture-user", StringComparison.OrdinalIgnoreCase),
                ResetAfterShoot = options.ResetAfterShoot,
                Iso = options.Iso,
                Shutter = options.Shutter,
                WhiteBalance = options.WhiteBalance,
                Aperture = options.Aperture,
                Exposure = options.Exposure,
            };

            Say("Starting capture...");
            Say($"  Mode={options.Command}, ApplySettings={request.ApplySettings}, ResetAfterShoot={request.ResetAfterShoot}");
            Say($"  ISO={request.Iso ?? "<unchanged>"}, Shutter={request.Shutter ?? "<unchanged>"}, WB={request.WhiteBalance ?? "<unchanged>"}, Aperture={request.Aperture ?? "<unchanged>"}, Exposure={(request.Exposure.HasValue ? request.Exposure.Value.ToString(CultureInfo.InvariantCulture) : "<unchanged>")}");

            var result = await adapter.CaptureToFileAsync(request, CancellationToken.None).ConfigureAwait(false);
            if (result == null || !result.Ok || string.IsNullOrWhiteSpace(result.File))
            {
                Say("Capture failed without output file.");
                return 4;
            }

            Say("Capture OK -> " + result.File);
            return 0;
        }
        catch (Exception ex)
        {
            try { logger.Error("Debug CLI failed", ex); } catch { }
            try { Console.Error.WriteLine(ex.ToString()); } catch { }
            return 10;
        }
    }

    private static bool HasArg(string[] args, params string[] names)
    {
        foreach (var raw in args ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var name in names)
                if (string.Equals(raw, name, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        return false;
    }

    private static string? GetArgValue(string[] args, params string[] names)
    {
        args = args ?? Array.Empty<string>();

        for (int i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (string.IsNullOrWhiteSpace(raw)) continue;

            foreach (var name in names)
            {
                if (string.Equals(raw, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) return args[i + 1]?.Trim().Trim('"');
                    return null;
                }

                var prefix = name + "=";
                if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return raw.Substring(prefix.Length).Trim().Trim('"');
            }
        }

        return null;
    }

    private static bool GetBoolArg(string[] args, bool defaultValue, params string[] names)
    {
        var raw = GetArgValue(args, names);
        if (raw == null)
            return HasArg(args, names) ? true : defaultValue;

        raw = raw.Trim();
        if (string.Equals(raw, "1") || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "on", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(raw, "0") || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(raw, "no", StringComparison.OrdinalIgnoreCase) || string.Equals(raw, "off", StringComparison.OrdinalIgnoreCase))
            return false;

        return defaultValue;
    }

    private static int? GetIntArg(string[] args, params string[] names)
    {
        var raw = GetArgValue(args, names);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : (int?)null;
    }

    private static double? GetDoubleArg(string[] args, params string[] names)
    {
        var raw = GetArgValue(args, names);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        raw = raw.Trim().Replace(',', '.');
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : (double?)null;
    }

    // -----------------------------------------------------------------------------------
    // Single-instance handling (vereinfacht gegenüber Windows: kein CloseMainWindow/WM_CLOSE,
    // da kein UI-Thread existiert - nur IPC-Shutdown, danach Kill-Fallback).
    // -----------------------------------------------------------------------------------

    private static Mutex? EnsureSingleInstance(RingLogger log, out bool owned)
    {
        owned = false;

        var exePath = SafeGetExePath();
        var hash = Md5Hex(exePath ?? "Photobox.CameraBridge.Gphoto2");
        var mutexName = "Photobox.CameraBridge.Gphoto2_" + hash;

        KillOtherInstances(exePath, log);

        var m = new Mutex(false, mutexName);
        try
        {
            var got = false;
            try
            {
                got = m.WaitOne(TimeSpan.FromSeconds(10), false);
                if (!got)
                {
                    log.Warn("OneInstance: existing instance did not exit in time -> forcing kill");
                    KillOtherInstances(exePath, log, forceKill: true);
                    got = m.WaitOne(TimeSpan.FromSeconds(10), false);
                }
            }
            catch (AbandonedMutexException)
            {
                got = true;
            }

            if (!got)
            {
                log.Error("OneInstance: mutex still owned by another process; continuing without single-instance lock", null);
                try { m.Dispose(); } catch { }
                return null;
            }

            owned = true;
            log.Info("OneInstance: acquired mutex " + mutexName);
            return m;
        }
        catch (Exception ex)
        {
            log.Error("OneInstance: failed to acquire mutex", ex);
            try { m.Dispose(); } catch { }
            return null;
        }
    }

    private static void KillOtherInstances(string? exePath, RingLogger log, bool forceKill = false)
    {
        string? pipeName = null;
        if (!forceKill)
        {
            try { pipeName = ReadPipeNameFromAppSettingsJson(AppContext.BaseDirectory) ?? DefaultPipeName; }
            catch { pipeName = DefaultPipeName; }
        }

        try
        {
            var cur = System.Diagnostics.Process.GetCurrentProcess();
            var curId = cur.Id;
            var name = cur.ProcessName;

            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                if (p == null) continue;
                if (p.Id == curId) { try { p.Dispose(); } catch { } continue; }

                try
                {
                    if (p.HasExited) continue;

                    var otherPath = SafeGetProcessPath(p);
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        if (string.IsNullOrWhiteSpace(otherPath)) continue;
                        if (!string.Equals(otherPath, exePath, StringComparison.OrdinalIgnoreCase)) continue;
                    }

                    log.Info($"OneInstance: shutting down PID {p.Id}...");

                    var exited = false;
                    if (!forceKill && pipeName != null)
                        exited = TrySendShutdownIpcAndWait(pipeName, log, p);

                    if (!exited)
                    {
                        log.Warn($"OneInstance: forcing Kill() on PID {p.Id}.");
                        try { p.Kill(entireProcessTree: true); } catch { }
                        try { p.WaitForExit(5000); } catch { }
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
        }
        catch (Exception ex)
        {
            log.Warn("OneInstance: failed to enumerate/close instances: " + ex.Message);
        }
    }

    private static bool TrySendShutdownIpcAndWait(string pipeName, RingLogger log, System.Diagnostics.Process targetProcess)
    {
        try
        {
            log.Info($"OneInstance: sending IPC shutdown to PID {targetProcess.Id} via pipe '{pipeName}'...");

            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(2000);

            var req = new Shared.PipeRequest { Cmd = Shared.Commands.Shutdown, Id = "sd" };
            byte[] reqBytes;
            using (var ms = new MemoryStream())
            {
                var ser = new DataContractJsonSerializer(typeof(Shared.PipeRequest));
                ser.WriteObject(ms, req);
                reqBytes = ms.ToArray();
            }

            var lenBuf = BitConverter.GetBytes(reqBytes.Length);
            client.Write(lenBuf, 0, 4);
            client.Write(reqBytes, 0, reqBytes.Length);
            client.Flush();

            try
            {
                client.ReadTimeout = 3000;
                var lb = new byte[4];
                int total = 0, n;
                while (total < 4 && (n = client.Read(lb, total, 4 - total)) > 0) total += n;
                if (total == 4)
                {
                    var rlen = BitConverter.ToInt32(lb, 0);
                    if (rlen > 0 && rlen < 64 * 1024)
                    {
                        var rb = new byte[rlen];
                        total = 0;
                        while (total < rlen && (n = client.Read(rb, total, rlen - total)) > 0) total += n;
                    }
                }
            }
            catch { }
        }
        catch (Exception ex)
        {
            log.Warn("OneInstance: IPC shutdown failed: " + ex.Message);
            return false;
        }

        log.Info($"OneInstance: IPC shutdown sent, waiting for PID {targetProcess.Id} to exit (7s)...");
        var exited = targetProcess.WaitForExit(7000);
        if (!exited)
            log.Warn($"OneInstance: PID {targetProcess.Id} did not exit after IPC shutdown.");
        return exited;
    }

    private static string? SafeGetExePath()
    {
        try { return System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName; }
        catch { return null; }
    }

    private static string? SafeGetProcessPath(System.Diagnostics.Process p)
    {
        try { return p?.MainModule?.FileName; }
        catch { return null; }
    }

    private static string Md5Hex(string s)
    {
        try
        {
            using var md5 = MD5.Create();
            var bytes = Encoding.UTF8.GetBytes(s ?? string.Empty);
            var hash = md5.ComputeHash(bytes);
            return BitConverter.ToString(hash).Replace("-", "");
        }
        catch
        {
            return (s ?? string.Empty).GetHashCode().ToString("X8");
        }
    }

    // -----------------------------------------------------------------------------------
    // Pipe-Name-Resolving: identisch zum Windows-Original (ReadPipeNameFromAppSettingsJson /
    // NormalizePipeName in Worker/Photobox.CameraBridge/Program.cs), inkl. Akzeptanz des
    // Legacy-Präfix "\\.\pipe\" (spec.md "Compatibility requirements").
    // -----------------------------------------------------------------------------------

    [DataContract]
    private sealed class AppSettingsRoot
    {
        [DataMember(Name = "pipeName")] public string? PipeName { get; set; }
        [DataMember(Name = "ipcPipeName")] public string? IpcPipeName { get; set; }
        [DataMember(Name = "ipc")] public IpcSection? Ipc { get; set; }
    }

    [DataContract]
    private sealed class IpcSection
    {
        [DataMember(Name = "pipeName")] public string? PipeName { get; set; }
    }

    private static string? ReadPipeNameFromAppSettingsJson(string baseDir)
    {
        try
        {
            var path = Path.Combine(baseDir, "appsettings.json");
            if (!File.Exists(path)) return null;

            using var fs = File.OpenRead(path);
            var ser = new DataContractJsonSerializer(typeof(AppSettingsRoot));
            var cfg = ser.ReadObject(fs) as AppSettingsRoot;

            var name = cfg?.Ipc?.PipeName ?? cfg?.PipeName ?? cfg?.IpcPipeName;
            return NormalizePipeName(name);
        }
        catch
        {
            return null; // best effort
        }
    }

    private static string? NormalizePipeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        name = name.Trim();

        const string prefix = @"\\.\pipe\";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            name = name.Substring(prefix.Length);

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
