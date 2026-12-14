using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

public sealed class CameraInfo
{
    public int Id { get; set; }
    public string? DisplayName { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? Port { get; set; }
    public bool IsConnected { get; set; }
}

public sealed class CameraSettings
{
    public string? Iso { get; set; }
    public string? Shutter { get; set; }
    public string? WhiteBalance { get; set; }
    public string? Aperture { get; set; }
    public string? Exposure { get; set; } // raw string, e.g. "0", "-0.3"

    public List<string> IsoOptions { get; set; } = new List<string>();
    public List<string> ShutterOptions { get; set; } = new List<string>();
    public List<string> WhiteBalanceOptions { get; set; } = new List<string>();
    public List<string> ApertureOptions { get; set; } = new List<string>();
    public List<string> ExposureOptions { get; set; } = new List<string>();
}

/// <summary>
/// Gecachter, threadsicher lesbarer Snapshot der zuletzt bekannten Kameraauswahl (Äquivalent zu
/// Worker/Photobox.CameraBridge/Core/CameraHost.CameraSnapshot). GetStatusSnapshot() lesen
/// Health-Pings niemals über den eigentlichen gphoto2-Aufrufpfad.
/// </summary>
public sealed class CameraSnapshot
{
    public static readonly CameraSnapshot Empty = new CameraSnapshot();

    public int? SelectedId { get; set; }
    public string? DisplayName { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? Serial { get; set; }
    public string? Port { get; set; }
}

/// <summary>
/// Fachliches Äquivalent zu Worker/Photobox.CameraBridge/Core/CameraHost.cs, implementiert
/// gegen GphotoCli statt Canon-EDSDK/Nikon-SDK/WIA (siehe WorkerLinux/plan.md Abschnitt 2).
/// Zwei Semaphoren wie im Original: _captureGate (Capture exklusiv), _switchGate (serialisiert
/// Select/Start/Stop).
/// </summary>
public sealed class GphotoCameraHost : IDisposable
{
    private readonly ICameraCli _cli;
    private readonly RingLogger _log;
    private readonly AppSettings _settings;

    private readonly SemaphoreSlim _captureGate = new SemaphoreSlim(1, 1);
    private readonly SemaphoreSlim _switchGate = new SemaphoreSlim(1, 1);

    private static readonly TimeSpan SwitchWaitCaptureTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LiveViewStopTimeout = TimeSpan.FromSeconds(5);

    // Namen der gphoto2-Config-Properties. "aperture" existiert nicht bei jeder Kamera/jedem
    // libgphoto2-Treiber unter diesem Namen - Fallback auf "f-number" (siehe GetSettingsUnsafe).
    private const string CfgIso = "iso";
    private const string CfgShutter = "shutterspeed";
    private const string CfgWhiteBalance = "whitebalance";
    private const string CfgAperture = "aperture";
    private const string CfgApertureFallback = "f-number";
    private const string CfgExposure = "exposurecompensation";

    public FrameHub FrameHub { get; } = new FrameHub();
    public GphotoLiveViewPump LiveView { get; }

    private readonly object _devicesLock = new object();
    private List<GphotoDevice> _devices = new List<GphotoDevice>();
    private readonly List<string?> _serialCache = new List<string?>(); // parallel to _devices, lazily filled

    private int? _selectedIndex;
    private GphotoDevice? _preferred; // zuletzt gewählte Kamera, übersteht Refresh
    private string? _usedApertureConfigName; // resolved on first successful GetSettings, "aperture" or "f-number"

    private readonly object _snapshotLock = new object();
    private CameraSnapshot _snapshot = CameraSnapshot.Empty;

    private volatile bool _cameraResponsive = true;
    public bool CameraResponsive => _cameraResponsive;

    public CameraSnapshot GetStatusSnapshot()
    {
        lock (_snapshotLock) return _snapshot;
    }

    public GphotoCameraHost(RingLogger log, AppSettings settings)
    {
        _log = log;
        _settings = settings;
        _cli = settings.ResolvedCameraBackend switch
        {
            "gphoto2" => new GphotoCli(settings.GphotoBinary, log),
            "v4l2" => new V4l2Cli(log),
            _ => new AutoCameraCli(new GphotoCli(settings.GphotoBinary, log), new V4l2Cli(log), log)
        };

        LiveView = new GphotoLiveViewPump(_cli, _log, _settings);
        LiveView.Stuck += () => _cameraResponsive = false;
    }

    // -----------------------------------------------------------------------------------
    // Refresh / enumeration
    // -----------------------------------------------------------------------------------

    public async Task RefreshAsync(bool preserveSelection = false)
    {
        var devices = await _cli.AutoDetectAsync(CancellationToken.None).ConfigureAwait(false);

        await _switchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_devicesLock)
            {
                var previous = GetStatusSnapshot();
                // Die ID ist ein Listenindex und kann sich bei der Gerätesuche verschieben.
                var selectedIndex = preserveSelection && previous.SelectedId.HasValue
                    ? devices.FindIndex(d => d.Port == previous.Port && d.Model == previous.DisplayName)
                    : -1;

                _devices = devices;
                _serialCache.Clear();
                for (int i = 0; i < devices.Count; i++) _serialCache.Add(null);

                if (selectedIndex >= 0)
                    _serialCache[selectedIndex] = previous.Serial;

                _selectedIndex = selectedIndex >= 0 ? selectedIndex : null;
                UpdateSnapshot(_selectedIndex);
            }
        }
        finally
        {
            _switchGate.Release();
        }

        _log.Info($"Refresh done. Found: {devices.Count} camera(s).");
    }

    public List<CameraInfo> GetCameraList()
    {
        List<GphotoDevice> snapshot;
        lock (_devicesLock) snapshot = _devices.ToList();

        return snapshot.Select((d, idx) =>
        {
            var (manufacturer, model) = SplitModel(d.Model);
            return new CameraInfo
            {
                Id = idx,
                DisplayName = d.Model,
                Manufacturer = manufacturer,
                Model = model,
                Serial = TryGetCachedSerial(idx),
                Port = d.Port,
                IsConnected = true
            };
        }).ToList();
    }

    private static (string? Manufacturer, string? Model) SplitModel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);
        var parts = raw.Trim().Split(' ', 2);
        return parts.Length == 2 ? (parts[0], parts[1]) : (raw, raw);
    }

    private string? TryGetCachedSerial(int idx)
    {
        lock (_devicesLock)
            return idx >= 0 && idx < _serialCache.Count ? _serialCache[idx] : null;
    }

    private async Task<string?> ResolveSerialAsync(int idx, string port, CancellationToken ct)
    {
        var cached = TryGetCachedSerial(idx);
        if (cached != null) return cached;

        var serial = await _cli.GetSummarySerialAsync(port, ct).ConfigureAwait(false) ?? port;

        lock (_devicesLock)
        {
            if (idx >= 0 && idx < _serialCache.Count)
                _serialCache[idx] = serial;
        }

        return serial;
    }

    public int? GetSelectedCameraId() => _selectedIndex;

    private void UpdateSnapshot(int? idx)
    {
        if (idx == null)
        {
            lock (_snapshotLock) _snapshot = CameraSnapshot.Empty;
            return;
        }

        GphotoDevice? dev;
        lock (_devicesLock)
            dev = (idx >= 0 && idx < _devices.Count) ? _devices[idx.Value] : null;

        if (dev == null)
        {
            lock (_snapshotLock) _snapshot = CameraSnapshot.Empty;
            return;
        }

        var (manufacturer, model) = SplitModel(dev.Model);
        var snap = new CameraSnapshot
        {
            SelectedId = idx,
            DisplayName = dev.Model,
            Manufacturer = manufacturer,
            Model = model,
            Serial = TryGetCachedSerial(idx.Value),
            Port = dev.Port
        };

        lock (_snapshotLock) _snapshot = snap;
        _preferred = dev;
    }

    // Nach Recovery darf nicht stillschweigend eine andere Kamera (z.B. die Webcam statt der
    // DSLR) übernommen werden. Vergleich über Modell, weil sich der USB-Port ändern kann.
    private int FindPreferredIndex()
    {
        lock (_devicesLock)
        {
            var wanted = _preferred;
            if (wanted == null) return _devices.Count > 0 ? 0 : -1;

            bool Same(GphotoDevice d) => d.Model == wanted.Model &&
                AutoCameraCli.IsV4l2Port(d.Port) == AutoCameraCli.IsV4l2Port(wanted.Port);

            var exact = _devices.FindIndex(d => Same(d) && d.Port == wanted.Port);
            return exact >= 0 ? exact : _devices.FindIndex(Same);
        }
    }

    public bool HasPreferredCamera() => FindPreferredIndex() >= 0;

    public async Task<bool> ReselectCameraAsync()
    {
        var idx = FindPreferredIndex();
        return idx >= 0 && await SelectCameraAsync(idx).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------------------
    // Selection
    // -----------------------------------------------------------------------------------

    public bool SelectCamera(int id) => SelectCameraAsync(id).GetAwaiter().GetResult();

    public async Task<bool> SelectCameraAsync(int id)
    {
        await _switchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<GphotoDevice> snapshot;
            lock (_devicesLock) snapshot = _devices;

            if (id < 0 || id >= snapshot.Count)
                return false;

            if (!await StopAllBeforeSwitchAsync().ConfigureAwait(false))
                return false;

            lock (_devicesLock)
            {
                if (id < 0 || id >= _devices.Count) return false;
            }

            _selectedIndex = id;
            var dev = snapshot[id];
            await ResolveSerialAsync(id, dev.Port, CancellationToken.None).ConfigureAwait(false);
            UpdateSnapshot(id);
            _cameraResponsive = true;

            _log.Info($"Selected camera: #{id} -> {dev.Model} (port {dev.Port})");
            return true;
        }
        finally
        {
            _switchGate.Release();
        }
    }

    public bool SelectCameraBySerial(string serial) => SelectCameraBySerialAsync(serial).GetAwaiter().GetResult();

    public async Task<bool> SelectCameraBySerialAsync(string serial)
    {
        await _switchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(serial)) return false;
            serial = serial.Trim();

            List<GphotoDevice> snapshot;
            lock (_devicesLock) snapshot = _devices.ToList();

            int idx = -1;
            for (int i = 0; i < snapshot.Count; i++)
            {
                var s = await ResolveSerialAsync(i, snapshot[i].Port, CancellationToken.None).ConfigureAwait(false);
                if (string.Equals(s, serial, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0) return false;

            if (!await StopAllBeforeSwitchAsync().ConfigureAwait(false))
                return false;

            _selectedIndex = idx;
            UpdateSnapshot(idx);
            _cameraResponsive = true;

            _log.Info($"Selected camera by serial: '{serial}' -> {snapshot[idx].Model}");
            return true;
        }
        finally
        {
            _switchGate.Release();
        }
    }

    private async Task<bool> StopAllBeforeSwitchAsync()
    {
        if (!await _captureGate.WaitAsync(SwitchWaitCaptureTimeout).ConfigureAwait(false))
        {
            _log.Warn("Camera switch rejected: capture still running (timeout).");
            return false;
        }

        try
        {
            await StopLiveViewHardAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task StopLiveViewHardAsync()
    {
        if (LiveView.IsRunning)
        {
            try { await LiveView.StopAsync(LiveViewStopTimeout).ConfigureAwait(false); }
            catch { }
        }

        try { await Task.Delay(150).ConfigureAwait(false); }
        catch { }
    }

    private bool TryGetSelectedDevice(out GphotoDevice device)
    {
        lock (_devicesLock)
        {
            var idx = _selectedIndex;
            if (idx == null || idx.Value < 0 || idx.Value >= _devices.Count)
            {
                device = null!;
                return false;
            }
            device = _devices[idx.Value];
            return true;
        }
    }

    // -----------------------------------------------------------------------------------
    // Settings
    // -----------------------------------------------------------------------------------

    public CameraSettings? GetSettings() => GetSettingsAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<CameraSettings?> GetSettingsAsync(CancellationToken ct)
    {
        if (!TryGetSelectedDevice(out var dev))
            return null;

        var iso = await _cli.GetConfigAsync(dev.Port, CfgIso, ct).ConfigureAwait(false);
        var shutter = await _cli.GetConfigAsync(dev.Port, CfgShutter, ct).ConfigureAwait(false);
        var wb = await _cli.GetConfigAsync(dev.Port, CfgWhiteBalance, ct).ConfigureAwait(false);

        var apertureName = _usedApertureConfigName ?? CfgAperture;
        var aperture = await _cli.GetConfigAsync(dev.Port, apertureName, ct).ConfigureAwait(false);
        if ((aperture == null || aperture.Current == null) && apertureName == CfgAperture)
        {
            var fallback = await _cli.GetConfigAsync(dev.Port, CfgApertureFallback, ct).ConfigureAwait(false);
            if (fallback != null && fallback.Current != null)
            {
                aperture = fallback;
                _usedApertureConfigName = CfgApertureFallback;
            }
        }
        else if (aperture != null && aperture.Current != null)
        {
            _usedApertureConfigName = apertureName;
        }

        var exposure = await _cli.GetConfigAsync(dev.Port, CfgExposure, ct).ConfigureAwait(false);

        return new CameraSettings
        {
            Iso = iso?.Current,
            Shutter = shutter?.Current,
            WhiteBalance = wb?.Current,
            Aperture = aperture?.Current,
            Exposure = exposure?.Current,

            IsoOptions = iso?.Choices ?? new List<string>(),
            ShutterOptions = shutter?.Choices ?? new List<string>(),
            WhiteBalanceOptions = wb?.Choices ?? new List<string>(),
            ApertureOptions = aperture?.Choices ?? new List<string>(),
            ExposureOptions = exposure?.Choices ?? new List<string>(),
        };
    }

    public async Task<bool> SetSettingsAsync(string? iso, string? shutter, string? wb, string? aperture, double? exposure)
    {
        if (string.IsNullOrWhiteSpace(iso) && string.IsNullOrWhiteSpace(shutter) &&
            string.IsNullOrWhiteSpace(wb) && string.IsNullOrWhiteSpace(aperture) && exposure is null)
            return true;

        if (!TryGetSelectedDevice(out var dev))
            return false;

        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var wasLiveViewRunning = LiveView.IsRunning;
            if (wasLiveViewRunning)
            {
                _log.Info("SetSettings while LiveView running -> stopping LiveView temporarily.");
                try { await LiveView.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                await Task.Delay(150).ConfigureAwait(false);
            }

            try
            {
                var values = BuildConfigValues(iso, shutter, wb, aperture, exposure);
                await RetryBusyAsync(() => _cli.SetConfigAsync(dev.Port, values, CancellationToken.None), "SetConfig").ConfigureAwait(false);
                await Task.Delay(120).ConfigureAwait(false);
                return true;
            }
            finally
            {
                if (wasLiveViewRunning)
                {
                    try { LiveView.Start(dev, FrameHub); }
                    catch (Exception ex) { _log.Warn("Restarting LiveView after SetSettings failed.", ex); }
                }
            }
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private Dictionary<string, string> BuildConfigValues(string? iso, string? shutter, string? wb, string? aperture, double? exposure)
    {
        var values = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(iso)) values[CfgIso] = iso;
        if (!string.IsNullOrWhiteSpace(shutter)) values[CfgShutter] = shutter;
        if (!string.IsNullOrWhiteSpace(wb)) values[CfgWhiteBalance] = wb;
        if (!string.IsNullOrWhiteSpace(aperture)) values[_usedApertureConfigName ?? CfgAperture] = aperture;
        if (exposure.HasValue) values[CfgExposure] = exposure.Value.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    // -----------------------------------------------------------------------------------
    // Capture
    // -----------------------------------------------------------------------------------

    public async Task<string> CaptureWithTemporarySettingsAsync(
        string targetFile,
        string? iso,
        string? shutter,
        string? wb,
        string? aperture,
        double? exposure,
        bool applySettings,
        bool restoreAfterShoot,
        bool startLiveViewAfterCapture = false)
    {
        if (string.IsNullOrWhiteSpace(targetFile))
            throw new ArgumentException("targetFile is empty", nameof(targetFile));

        var dir = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        await _captureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!TryGetSelectedDevice(out var dev))
                throw new InvalidOperationException("No camera selected.");

            _log.Info($"CaptureWithTemporarySettingsAsync port={dev.Port} model={dev.Model} apply={applySettings} restoreAfter={restoreAfterShoot}");

            var wasLiveViewRunning = LiveView.IsRunning;
            if (wasLiveViewRunning)
            {
                _log.Info("Capture while LiveView running -> stopping LiveView temporarily.");
                try { await LiveView.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                await Task.Delay(250).ConfigureAwait(false);
            }

            CameraSettings? old = null;
            if (applySettings && restoreAfterShoot)
                old = await GetSettingsAsync(CancellationToken.None).ConfigureAwait(false);

            try
            {
                if (applySettings)
                {
                    var values = BuildConfigValues(iso, shutter, wb, aperture, exposure);
                    await RetryBusyAsync(() => _cli.SetConfigAsync(dev.Port, values, CancellationToken.None), "ApplySettings").ConfigureAwait(false);
                    await Task.Delay(150).ConfigureAwait(false);
                }

                var captureResult = await RetryBusyAsync(
                    () => _cli.CaptureImageAndDownloadAsync(dev.Port, targetFile, TimeSpan.FromSeconds(30), CancellationToken.None),
                    "CaptureImageAndDownload").ConfigureAwait(false);

                if (!captureResult.Ok)
                    throw new InvalidOperationException("gphoto2 capture failed: " + captureResult.StdErr);

                if (!File.Exists(targetFile) || new FileInfo(targetFile).Length == 0)
                    _log.Warn("Capture finished but file missing/empty: " + targetFile);

                _log.Info("Capture complete: " + targetFile);
                return targetFile;
            }
            finally
            {
                try
                {
                    if (applySettings && restoreAfterShoot && old != null)
                    {
                        var restoreValues = BuildConfigValues(old.Iso, old.Shutter, old.WhiteBalance, old.Aperture,
                            TryParseExposureValue(old.Exposure));
                        await RetryBusyAsync(() => _cli.SetConfigAsync(dev.Port, restoreValues, CancellationToken.None), "RestoreSettings").ConfigureAwait(false);
                        await Task.Delay(100).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    _log.Warn("RestoreSettings failed after capture.", ex);
                }

                if (wasLiveViewRunning || startLiveViewAfterCapture)
                {
                    try { LiveView.Start(dev, FrameHub); }
                    catch (Exception ex) { _log.Warn("Restarting LiveView after capture failed.", ex); }
                }
            }
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private static double? TryParseExposureValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim().Replace(',', '.');
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
    }

    // -----------------------------------------------------------------------------------
    // LiveView
    // -----------------------------------------------------------------------------------

    public void StartLiveView()
    {
        _switchGate.Wait();
        try
        {
            if (!TryGetSelectedDevice(out var dev))
                throw new InvalidOperationException("No camera selected.");

            if (LiveView.IsRunning)
            {
                _log.Info("StartLiveView skipped because already running.");
                return;
            }

            LiveView.Start(dev, FrameHub);
        }
        finally
        {
            _switchGate.Release();
        }
    }

    public void StopLiveView()
    {
        _switchGate.Wait();
        try
        {
            StopLiveViewHardAsync().GetAwaiter().GetResult();
        }
        finally
        {
            _switchGate.Release();
        }
    }

    /// <summary>
    /// gphoto2-CLI hält zwischen Aufrufen keine persistente SDK-Verbindung (anders als die
    /// Windows-SDKs) - jeder Aufruf öffnet/schließt das Gerät selbst. "Schließen" reduziert sich
    /// daher auf das Stoppen eines eventuell laufenden LiveView-Streaming-Prozesses, siehe
    /// WorkerLinux/spec.md ("camera-map.json hat keine Entsprechung, da libgphoto2 Kameras
    /// selbst über eigene Camlibs erkennt").
    /// </summary>
    public void TryCloseSelectedCameraConnection()
    {
        try { StopLiveView(); }
        catch (Exception ex) { _log.Warn("TryCloseSelectedCameraConnection: StopLiveView failed: " + ex.Message); }
    }

    /// <summary>
    /// Harte Kamera-Recovery (Äquivalent zu CameraHost.TryHardRecoverAsync): LiveView stoppen,
    /// Geräte per "gphoto2 --auto-detect" neu enumerieren (einzige Linux-Entsprechung zu einem
    /// Reconnect, siehe spec.md "Explicit external limitation"), Kamera 0 neu auswählen.
    /// </summary>
    public async Task<bool> TryHardRecoverAsync()
    {
        try { await LiveView.StopAsync().ConfigureAwait(false); } catch { }
        try { TryCloseSelectedCameraConnection(); } catch { }

        try
        {
            var refreshTask = RefreshAsync();
            var winner = await Task.WhenAny(refreshTask, Task.Delay(TimeSpan.FromSeconds(8))).ConfigureAwait(false);
            if (winner != refreshTask)
            {
                _log.Warn("TryHardRecoverAsync: RefreshAsync timed out after 8s - camera still unresponsive.");
                return false;
            }
            await refreshTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn("TryHardRecoverAsync: RefreshAsync failed: " + ex.Message);
            return false;
        }

        try
        {
            if (await ReselectCameraAsync().ConfigureAwait(false))
            {
                _log.Info("TryHardRecoverAsync: camera reselected after hard reconnect.");
                return true;
            }

            _log.Warn("TryHardRecoverAsync: previously selected camera not found after refresh.");
        }
        catch (Exception ex)
        {
            _log.Warn("TryHardRecoverAsync: reselect failed: " + ex.Message);
        }

        return false;
    }

    // -----------------------------------------------------------------------------------
    // Retry/backoff for "device busy" (Äquivalent zu CameraHost.RetryBusyAsync)
    // -----------------------------------------------------------------------------------

    private async Task<GphotoResult> RetryBusyAsync(Func<Task<GphotoResult>> action, string op, int maxAttempts = 8, int firstDelayMs = 200)
    {
        var delay = firstDelayMs;

        for (int attempt = 1; ; attempt++)
        {
            var result = await action().ConfigureAwait(false);
            if (result.Ok || !GphotoCli.LooksLikeBusy(result.StdErr) || attempt >= maxAttempts)
                return result;

            _log.Warn($"{op}: device busy (attempt {attempt}/{maxAttempts}) -> retry in {delay}ms");
            await Task.Delay(delay).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 2000);
        }
    }

    public void Dispose()
    {
        try { StopLiveView(); } catch { }
        try { _captureGate.Dispose(); } catch { }
        try { _switchGate.Dispose(); } catch { }
    }
}
