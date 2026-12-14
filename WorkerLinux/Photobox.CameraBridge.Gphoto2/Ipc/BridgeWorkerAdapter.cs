using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Photobox.CameraBridge.Gphoto2.Core;
using Shared = Photobox.Bridge.Shared;

namespace Photobox.CameraBridge.Gphoto2.Ipc;

/// <summary>
/// Fachliches Äquivalent zu Worker/Photobox.CameraBridge/Ipc/BridgeWorkerAdapter.cs (siehe
/// WorkerLinux/plan.md Abschnitt 2), implementiert IBridgeWorker komplett gegen
/// GphotoCameraHost/GphotoUsbWatchdog.
/// </summary>
public sealed class BridgeWorkerAdapter : IBridgeWorker
{
    private readonly GphotoCameraHost _host;
    private readonly GphotoUsbWatchdog? _watchdog;
    private readonly AppSettings _settings;

    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    // Doppel-Capture-Sperre: 0 = frei, 1 = ein Capture läuft. Wird VOR dem _gate gesetzt, damit
    // ein zweiter Capture sofort abgelehnt wird (siehe Windows-Original: FIX_PLAN.md).
    private int _captureInFlight;

    public BridgeWorkerAdapter(GphotoCameraHost host, GphotoUsbWatchdog? watchdog, AppSettings settings)
    {
        _host = host;
        _watchdog = watchdog;
        _settings = settings;
    }

    private static double? TryParseExposure(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
    }

    private static async Task WaitForFileStableAsync(string? path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        const int timeoutMs = 5000;
        const int pollMs = 120;

        var sw = Stopwatch.StartNew();
        long lastLen = -1;
        int stableHits = 0;

        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 0)
                {
                    var len = fi.Length;

                    try
                    {
                        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    }
                    catch
                    {
                        await Task.Delay(pollMs, ct).ConfigureAwait(false);
                        continue;
                    }

                    if (len == lastLen)
                    {
                        stableHits++;
                        if (stableHits >= 2) return;
                    }
                    else
                    {
                        lastLen = len;
                        stableHits = 0;
                    }
                }
            }
            catch { }

            await Task.Delay(pollMs, ct).ConfigureAwait(false);
        }
    }

    private static string? RecoveryStateToWireString(CameraRecoveryState? state) => state switch
    {
        CameraRecoveryState.Normal => "normal",
        CameraRecoveryState.Cooldown => "cooldown",
        CameraRecoveryState.LockedFault => "locked_fault",
        _ => null
    };

    private string ComputeLastFrameUtc()
    {
        try
        {
            var lastTick = _host.FrameHub.LastFrameTick;
            if (lastTick <= 0) return DateTime.UtcNow.ToString("O");

            var now = Stopwatch.GetTimestamp();
            var ms = (long)((now - lastTick) * 1000.0 / Stopwatch.Frequency);
            if (ms < 0) return DateTime.UtcNow.ToString("O");

            return DateTime.UtcNow.AddMilliseconds(-ms).ToString("O");
        }
        catch
        {
            return DateTime.UtcNow.ToString("O");
        }
    }

    public Task<Shared.WorkerStatusDto> GetStatusAsync(CancellationToken ct)
    {
        // Darf NIEMALS auf den eigentlichen gphoto2-Aufrufpfad blockieren - das würde den
        // Health-Ping lahmlegen, falls gerade z.B. ein RefreshAsync() gegen eine wedged Kamera
        // hängt. Nur den Cache (GphotoCameraHost.GetStatusSnapshot()) lesen.
        var snap = _host.GetStatusSnapshot();

        long total = _host.FrameHub.TotalFrames;
        long lastTick = _host.FrameHub.LastFrameTick;

        long? ageMs = null;
        string? lastUtc = null;

        if (lastTick > 0)
        {
            var now = Stopwatch.GetTimestamp();
            var ms = (long)((now - lastTick) * 1000.0 / Stopwatch.Frequency);
            if (ms >= 0)
            {
                ageMs = ms;
                lastUtc = DateTime.UtcNow.AddMilliseconds(-ms).ToString("O");
            }
        }

        var dto = new Shared.WorkerStatusDto
        {
            LiveViewRunning = _host.LiveView.IsRunning,
            Selected = snap.DisplayName,
            Manufacturer = snap.Manufacturer,
            Model = snap.Model,
            Serial = snap.Serial,
            FramesTotal = total,
            FrameAgeMs = ageMs,
            LastFrameUtc = lastUtc,
            Source = new Shared.StreamSourceDto { Serial = snap.Serial, Id = snap.SelectedId },
            WatchdogEnabled = _watchdog != null && _watchdog.Enabled,
            CameraResponsive = _host.CameraResponsive,
            RecoveryState = RecoveryStateToWireString(_watchdog?.RecoveryState),
            RecoveryReason = _watchdog?.RecoveryReason,
            RecoveryCooldownUntilUtc = _watchdog?.RecoveryCooldownUntilUtc?.ToString("O")
        };

        return Task.FromResult(dto);
    }

    public Task<Shared.OkDto> ResetCameraRecoveryAsync(CancellationToken ct)
    {
        _watchdog?.ManualReset();
        return Task.FromResult(new Shared.OkDto { Ok = true });
    }

    public async Task<bool> SetSettingsAsync(Shared.CameraSettingsDtoPartial patch, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Wie im Windows-Original: der Patch für "settings.set" übernimmt nur ISO/Shutter/WB
            // (siehe Worker/Photobox.CameraBridge/Ipc/BridgeWorkerAdapter.cs) - Aperture/Exposure
            // werden hier bewusst NICHT gesetzt, um das bestehende IPC-Verhalten 1:1 zu erhalten.
            return await _host.SetSettingsAsync(
                patch?.Iso,
                patch?.Shutter,
                patch?.WhiteBalance,
                aperture: null,
                exposure: null
            ).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<List<Shared.CameraInfoDto>> GetCamerasAsync(CancellationToken ct)
    {
        var list = _host.GetCameraList()
            .Select(c => new Shared.CameraInfoDto
            {
                Id = c.Id,
                DisplayName = c.DisplayName,
                Manufacturer = c.Manufacturer,
                Model = c.Model,
                Serial = c.Serial,
                Port = c.Port,
                IsConnected = c.IsConnected
            })
            .ToList();

        return Task.FromResult(list);
    }

    public async Task<bool> SelectCameraAsync(Shared.SelectRequestDto req, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try { _host.StopLiveView(); } catch { }

            var serial = req?.Serial;
            var id = req?.Id;

            if (!string.IsNullOrWhiteSpace(serial))
                return await _host.SelectCameraBySerialAsync(serial).ConfigureAwait(false);

            if (id.HasValue)
                return await _host.SelectCameraAsync(id.Value).ConfigureAwait(false);

            return false;
        }
        finally { _gate.Release(); }
    }

    public async Task RefreshAsync(Shared.RefreshRequestDto req, CancellationToken ct)
    {
        int ms = (req != null && req.TimeoutMs > 0) ? req.TimeoutMs : 4000;

        await _gate.WaitAsync(ct).ConfigureAwait(false);

        var wdOld = _watchdog != null && _watchdog.Enabled;
        if (_watchdog != null) _watchdog.Enabled = false;

        Task refreshTask;
        try
        {
            refreshTask = _host.RefreshAsync(preserveSelection: true);
        }
        catch
        {
            try { if (_watchdog != null) _watchdog.Enabled = wdOld; } catch { }
            _gate.Release();
            throw;
        }

        _ = refreshTask.ContinueWith(_ =>
        {
            try { if (_watchdog != null) _watchdog.Enabled = wdOld; } catch { }
            try { _gate.Release(); } catch { }
        }, TaskScheduler.Default);

        var done = await Task.WhenAny(refreshTask, Task.Delay(ms, ct)).ConfigureAwait(false);
        if (done != refreshTask)
            throw new TimeoutException("refresh_timeout");

        await refreshTask.ConfigureAwait(false);
    }

    // Verhindert, dass ein externer Aufrufer LiveView während COOLDOWN/LOCKED_FAULT erneut
    // anstößt und damit den Circuit Breaker umgeht (siehe CAMERA_RECOVERY_CIRCUIT_BREAKER.md).
    private void ThrowIfRecoveryBlocksCameraOps()
    {
        var state = _watchdog?.RecoveryState;
        if (state != CameraRecoveryState.Cooldown && state != CameraRecoveryState.LockedFault)
            return;

        var until = _watchdog!.RecoveryCooldownUntilUtc;
        var suffix = until.HasValue ? " (cooldown bis " + until.Value.ToString("O") + ")" : "";

        throw new BridgeErrorException(
            Shared.ErrorCodes.DeviceBusy,
            "camera recovery circuit breaker ist " + RecoveryStateToWireString(state) + suffix +
            " - LiveView/Recovery bleibt bewusst aus, bis der Circuit Breaker wieder NORMAL ist.");
    }

    public async Task StartLiveViewAsync(CancellationToken ct)
    {
        ThrowIfRecoveryBlocksCameraOps();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { _host.StartLiveView(); }
        finally { _gate.Release(); }
    }

    public async Task StopLiveViewAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { _host.StopLiveView(); }
        finally { _gate.Release(); }
    }

    public Task<int> GetLiveViewFpsAsync(CancellationToken ct) => Task.FromResult(_host.LiveView.TargetFps);

    public Task SetLiveViewFpsAsync(int fps, CancellationToken ct)
    {
        _host.LiveView.SetTargetFps(fps);
        return Task.CompletedTask;
    }

    public async Task<Shared.CameraSettingsDto?> GetSettingsAsync(CancellationToken ct)
    {
        var s = await _host.GetSettingsAsync(ct).ConfigureAwait(false);
        if (s == null) return null;

        return new Shared.CameraSettingsDto
        {
            Iso = s.Iso,
            Shutter = s.Shutter,
            WhiteBalance = s.WhiteBalance,

            Aperture = s.Aperture,
            Exposure = TryParseExposure(s.Exposure),

            IsoOptions = s.IsoOptions,
            ShutterOptions = s.ShutterOptions,
            WhiteBalanceOptions = s.WhiteBalanceOptions,
            ApertureOptions = s.ApertureOptions,
            ExposureOptions = s.ExposureOptions,
        };
    }

    private static bool LooksLikeDeviceBusy(Exception ex) =>
        GphotoCli.LooksLikeBusy(ex?.Message);

    /// <summary>
    /// Führt den Capture aus und versucht bei dauerhaftem "device busy" GENAU EINMAL eine harte
    /// Recovery (host.TryHardRecoverAsync -> einmaliger Retry), analog zum Windows-Original.
    /// </summary>
    private async Task<string> CaptureWithBusyRecoveryAsync(
        string target, Shared.CaptureRequestDto? req, bool apply, bool resetAfter)
    {
        try
        {
            return await _host.CaptureWithTemporarySettingsAsync(
                target, req?.Iso, req?.Shutter, req?.WhiteBalance, req?.Aperture, req?.Exposure,
                apply, resetAfter).ConfigureAwait(false);
        }
        catch (Exception ex) when (LooksLikeDeviceBusy(ex))
        {
            ThrowIfRecoveryBlocksCameraOps();

            var recovered = await _host.TryHardRecoverAsync().ConfigureAwait(false);
            if (!recovered)
                throw;

            return await _host.CaptureWithTemporarySettingsAsync(
                target, req?.Iso, req?.Shutter, req?.WhiteBalance, req?.Aperture, req?.Exposure,
                apply, resetAfter).ConfigureAwait(false);
        }
    }

    public async Task<Shared.CaptureFileResultDto> CaptureToFileAsync(Shared.CaptureRequestDto req, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _captureInFlight, 1, 0) != 0)
            throw new BridgeErrorException(Shared.ErrorCodes.DeviceBusy, "capture already in progress");

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var apply = req != null && req.ApplySettings;
                var resetAfter = req?.ResetAfterShoot ?? true;

                var folder = AppSettingsLoader.ResolveCaptureFolder(_settings);
                Directory.CreateDirectory(folder);

                string target;
                if (!string.IsNullOrWhiteSpace(req?.Path))
                    target = Path.IsPathRooted(req.Path) ? req.Path : Path.Combine(folder, req.Path.TrimStart('/'));
                else if (!string.IsNullOrWhiteSpace(req?.FileName))
                    target = Path.Combine(folder, Path.GetFileName(req.FileName));
                else
                    target = Path.Combine(folder, "pb_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg");

                if (req != null && !req.Overwrite && File.Exists(target))
                {
                    var dir = Path.GetDirectoryName(target);
                    var name = Path.GetFileNameWithoutExtension(target);
                    var ext = Path.GetExtension(target);
                    target = Path.Combine(dir ?? folder, name + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
                }

                var td = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(td))
                    Directory.CreateDirectory(td);

                var wdOld = _watchdog != null && _watchdog.Enabled;
                if (_watchdog != null) _watchdog.Enabled = false;

                string file;
                try
                {
                    file = await CaptureWithBusyRecoveryAsync(target, req, apply, resetAfter).ConfigureAwait(false);

                    await WaitForFileStableAsync(file ?? target, ct).ConfigureAwait(false);
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (_watchdog != null) _watchdog.Enabled = wdOld;
                }

                return new Shared.CaptureFileResultDto { Ok = true, File = file };
            }
            finally { _gate.Release(); }
        }
        finally
        {
            Interlocked.Exchange(ref _captureInFlight, 0);
        }
    }

    public async Task<byte[]> CaptureJpegAsync(Shared.CaptureRequestDto req, CancellationToken ct)
    {
        var tmpName = "pb_tmp_" + Guid.NewGuid().ToString("N") + ".jpg";

        var res = await CaptureToFileAsync(new Shared.CaptureRequestDto
        {
            Mode = "file",
            Overwrite = true,
            FileName = tmpName,

            ApplySettings = req != null && req.ApplySettings,
            ResetAfterShoot = req == null || req.ResetAfterShoot,

            Iso = req?.Iso,
            Shutter = req?.Shutter,
            WhiteBalance = req?.WhiteBalance,
            Aperture = req?.Aperture,
            Exposure = req?.Exposure,
        }, ct).ConfigureAwait(false);

        var bytes = await File.ReadAllBytesAsync(res.File!, ct).ConfigureAwait(false);
        try { File.Delete(res.File!); } catch { }
        return bytes;
    }

    public Task<Shared.WatchdogDto> GetWatchdogAsync(CancellationToken ct) =>
        Task.FromResult(new Shared.WatchdogDto { Enabled = _watchdog != null && _watchdog.Enabled });

    public Task<Shared.WatchdogDto> SetWatchdogAsync(bool enabled, CancellationToken ct)
    {
        if (_watchdog != null) _watchdog.Enabled = enabled;
        return Task.FromResult(new Shared.WatchdogDto { Enabled = enabled });
    }

    public async Task<(long Seq, byte[]? Jpeg, string? LastFrameUtc)> WaitNextFrameAsync(long lastSeq, int timeoutMs, CancellationToken ct)
    {
        int ms = timeoutMs > 0 ? timeoutMs : 1500;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ms);
        var (seq, jpg) = await _host.FrameHub.WaitNextAsync(lastSeq, cts.Token).ConfigureAwait(false);
        return (seq, jpg, ComputeLastFrameUtc());
    }
}
