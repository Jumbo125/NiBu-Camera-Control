using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

public enum CameraRecoveryState
{
    Normal,
    Cooldown,
    LockedFault
}

/// <summary>
/// Circuit-Breaker-Neuimplementierung exakt nach CAMERA_RECOVERY_CIRCUIT_BREAKER.md (DEV-Root)
/// und dem fachlichen Vorbild Worker/Photobox.CameraBridge/Core/UsbReconnectWatchdog.cs (siehe
/// WorkerLinux/plan.md Abschnitt 2). Unterschied zum Windows-Original: es gibt KEINEN gezielten
/// PnP-/USB-Reset im Prozess (TargetedUsbReset hat keine Linux-Entsprechung ohne hartcodierte
/// Geräte-IDs, siehe spec.md "Explicit external limitation") - ein "harter" Reconnect bedeutet
/// hier ausschließlich: LiveView stoppen, erneut "gphoto2 --auto-detect" enumerieren, Kamera 0
/// neu auswählen. Erfolg zählt weiterhin nur bei echtem Frame/Capture, nicht bei "Kamera wieder
/// in der Liste".
/// </summary>
public sealed class GphotoUsbWatchdog : IDisposable
{
    private readonly GphotoCameraHost _host;
    private readonly RingLogger _log;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private volatile bool _enabled = true;
    private volatile bool _liveViewDesired;
    private volatile bool _hadCamera;

    private DateTime _lastAttemptUtc = DateTime.MinValue;
    private int _reconnectInProgress;

    private volatile bool _forceReconnectRequested;

    private const int HintAfterAttempts = 5;
    private int _consecutiveFailedAttempts;

    private static readonly TimeSpan CooldownDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LockedFaultAutoRetryDelay = TimeSpan.FromMinutes(45);
    private static readonly TimeSpan RestartBreadcrumbValidFor = TimeSpan.FromHours(1);
    private static readonly TimeSpan RestartBreadcrumbClearAfterHealthy = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RealSuccessWaitTimeout = TimeSpan.FromSeconds(6);

    private readonly object _stateLock = new object();
    private CameraRecoveryState _state = CameraRecoveryState.Normal;
    private DateTime _cooldownUntilUtc;
    private DateTime _lockedFaultSinceUtc;
    private bool _lockedFaultAutoRetryDone;
    private string? _lastFaultReason;

    private DateTime _watchdogStartedUtc;
    private RestartBreadcrumb? _pendingRestartBreadcrumb;
    private bool _breadcrumbCleared;

    /// <summary>
    /// Wird für ONE_WORKER_RESTART aufgerufen: soll den Worker-Prozess geordnet beenden (analog
    /// zum "worker.shutdown"-IPC-Pfad). Der ApiServer erkennt danach die verschwundene Pipe und
    /// startet den Worker über seine bereits vorhandene Supervisor-Logik neu.
    /// </summary>
    public Action? RequestWorkerRestart { get; set; }

    public CameraRecoveryState RecoveryState { get { lock (_stateLock) return _state; } }
    public string? RecoveryReason { get { lock (_stateLock) return _lastFaultReason; } }

    public DateTime? RecoveryCooldownUntilUtc
    {
        get
        {
            lock (_stateLock)
                return _state == CameraRecoveryState.Cooldown ? (DateTime?)_cooldownUntilUtc : null;
        }
    }

    private static readonly TimeSpan ForcedBaseDelay = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan ForcedMaxDelay = TimeSpan.FromSeconds(20);
    private int _forcedAttemptStreak;

    public GphotoUsbWatchdog(GphotoCameraHost host, RingLogger log)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log;

        _host.LiveView.Stuck += OnLiveViewStuck;
    }

    private void OnLiveViewStuck()
    {
        _log?.Warn("Watchdog: LiveView meldet sich als blockiert (wiederholtes Restart-Versagen) -> harter Reconnect wird angefordert.");
        _forceReconnectRequested = true;
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            _log?.Info("Watchdog: " + (value ? "ENABLED" : "DISABLED"));
        }
    }

    public bool LiveViewDesired => _liveViewDesired;

    public void SetLiveViewDesired(bool desired) => _liveViewDesired = desired;

    public void Start()
    {
        if (_cts != null) return;

        _watchdogStartedUtc = DateTime.UtcNow;
        LoadRestartBreadcrumbOnStartup();

        _cts = new CancellationTokenSource();
        _hadCamera = SafeHasCamera();

        _loopTask = Task.Run(() => Loop(_cts.Token));
        _log?.Info("Watchdog: started. baseline camera=" + _hadCamera);
    }

    private async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(800, ct).ConfigureAwait(false); } catch { }
            if (ct.IsCancellationRequested) break;

            if (!Enabled) continue;

            MaybeClearBreadcrumbAfterHealthyStartup();

            var state = RecoveryState;

            if (state == CameraRecoveryState.LockedFault)
            {
                if (IsLockedFaultAutoRetryDue())
                {
                    _log?.Warn($"Watchdog: LOCKED_FAULT - einmaliger langer Auto-Retry nach {LockedFaultAutoRetryDelay.TotalMinutes} min.");
                    await RunControlledRetryAsync(ct, fromLockedFault: true).ConfigureAwait(false);
                }
                continue;
            }

            if (state == CameraRecoveryState.Cooldown)
            {
                if (DateTime.UtcNow >= RecoveryCooldownUntilUtc)
                    await RunControlledRetryAsync(ct, fromLockedFault: false).ConfigureAwait(false);
                continue;
            }

            // state == Normal
            bool hasCamera = SafeHasCamera();
            bool forceReconnect = _forceReconnectRequested;

            if (hasCamera && !forceReconnect)
            {
                _hadCamera = true;
                _forcedAttemptStreak = 0;
                continue;
            }

            if (_hadCamera)
            {
                _hadCamera = false;

                if (SafeIsLiveViewRunning() || forceReconnect)
                    _liveViewDesired = true;

                _log?.Warn("Watchdog: camera LOST" + (forceReconnect ? " (forced)" : "") +
                    ". liveViewDesired=" + _liveViewDesired + " -> reconnect loop begins.");
            }

            var now = DateTime.UtcNow;

            if (forceReconnect)
            {
                var requiredDelay = TimeSpan.FromSeconds(Math.Min(
                    ForcedBaseDelay.TotalSeconds * Math.Pow(2, _forcedAttemptStreak),
                    ForcedMaxDelay.TotalSeconds));

                if ((now - _lastAttemptUtc) < requiredDelay)
                    continue;

                _lastAttemptUtc = now;
                _forceReconnectRequested = false;

                await RunSingleRecoveryEpisodeAsync(ct).ConfigureAwait(false);
                continue;
            }

            // Unforced "Kamera physisch fehlt": fixer 2.5s-Retry ohne Circuit Breaker (kein
            // Reset-Sturm-Risiko, da hier ohnehin keine Reset-Aktion stattfindet).
            if ((now - _lastAttemptUtc) < TimeSpan.FromSeconds(2.5))
                continue;

            _lastAttemptUtc = now;
            await AttemptReconnect(ct, hard: false).ConfigureAwait(false);
        }
    }

    private bool SafeHasCamera()
    {
        try
        {
            var list = _host.GetCameraList();
            return list != null && list.Count > 0;
        }
        catch { return false; }
    }

    private bool SafeIsLiveViewRunning()
    {
        try { return _host.LiveView.IsRunning; }
        catch { return false; }
    }

    // -----------------------------------------------------------------------------------
    // Circuit-Breaker-Episoden
    // -----------------------------------------------------------------------------------

    private async Task RunSingleRecoveryEpisodeAsync(CancellationToken ct)
    {
        if (HasValidRestartBreadcrumb())
        {
            _log?.Warn("Watchdog: erneutes busy/Stuck-Signal so kurz nach automatischem " +
                "Worker-Neustart -> direkt LOCKED_FAULT statt einer weiteren vollen Runde " +
                "(Breadcrumb vom " + _pendingRestartBreadcrumb!.TimestampUtc + ").");
            EnterLockedFault("Wiederkehrendes busy/Stuck-Problem kurz nach automatischem Worker-Neustart.");
            return;
        }

        _log?.Warn("Watchdog: SINGLE_RECOVERY - genau ein gezielter Reconnect-Versuch.");
        var ok = await AttemptReconnect(ct, hard: true, verifyRealSuccess: true).ConfigureAwait(false);

        if (ok)
        {
            EnterNormalOnVerifiedSuccess();
            return;
        }

        EnterCooldown("SINGLE_RECOVERY ohne verifizierten Erfolg (kein Frame/Capture nach Reconnect).");
    }

    private async Task RunControlledRetryAsync(CancellationToken ct, bool fromLockedFault)
    {
        _log?.Warn("Watchdog: " + (fromLockedFault ? "LOCKED_FAULT-Auto-Retry" : "CONTROLLED_RETRY") + " - einzelner Versuch.");

        var ok = await AttemptReconnect(ct, hard: true, verifyRealSuccess: true).ConfigureAwait(false);

        if (ok)
        {
            EnterNormalOnVerifiedSuccess();
            return;
        }

        if (fromLockedFault)
        {
            lock (_stateLock) _lockedFaultAutoRetryDone = true;
            _log?.Warn("Watchdog: langer Auto-Retry aus LOCKED_FAULT ohne Erfolg -> bleibt LOCKED_FAULT.");
            return;
        }

        await RunOneWorkerRestartAsync().ConfigureAwait(false);
    }

    private Task RunOneWorkerRestartAsync()
    {
        _log?.Error("Watchdog: CONTROLLED_RETRY nach COOLDOWN fehlgeschlagen -> ONE_WORKER_RESTART (einmaliger, geordneter Worker-Neustart).", null);

        WriteRestartBreadcrumb("CONTROLLED_RETRY nach COOLDOWN fehlgeschlagen.");

        var restart = RequestWorkerRestart;
        if (restart == null)
        {
            _log?.Warn("Watchdog: kein RequestWorkerRestart-Callback registriert -> direkt LOCKED_FAULT.");
            EnterLockedFault("ONE_WORKER_RESTART nicht verfügbar (kein Callback registriert).");
            return Task.CompletedTask;
        }

        try { restart(); }
        catch (Exception ex) { _log?.Warn("Watchdog: RequestWorkerRestart failed: " + ex.Message); }

        return Task.CompletedTask;
    }

    private void EnterCooldown(string reason)
    {
        lock (_stateLock)
        {
            _state = CameraRecoveryState.Cooldown;
            _cooldownUntilUtc = DateTime.UtcNow + CooldownDuration;
            _lastFaultReason = reason;
        }

        try { _host.StopLiveView(); } catch { }

        _log?.Warn($"Watchdog: -> COOLDOWN bis {_cooldownUntilUtc:O}. Grund: {reason}");
    }

    private void EnterLockedFault(string reason)
    {
        lock (_stateLock)
        {
            _state = CameraRecoveryState.LockedFault;
            _lockedFaultSinceUtc = DateTime.UtcNow;
            _lockedFaultAutoRetryDone = false;
            _lastFaultReason = reason;
        }

        try { _host.StopLiveView(); } catch { }

        _log?.Error("Watchdog: -> LOCKED_FAULT. Grund: " + reason + " Betreiberhinweis: Kamera, " +
            "Netzteil, Kabel und USB-Port prüfen. Keine weiteren automatischen Reconnects/" +
            $"Worker-Neustarts. Manueller Reset erforderlich (oder ein einzelner Auto-Retry nach " +
            $"{LockedFaultAutoRetryDelay.TotalMinutes} min).", null);
    }

    private void EnterNormalOnVerifiedSuccess()
    {
        lock (_stateLock)
        {
            _state = CameraRecoveryState.Normal;
            _lastFaultReason = null;
        }

        _forcedAttemptStreak = 0;
        _consecutiveFailedAttempts = 0;
        TryDeleteRestartBreadcrumb();

        _log?.Info("Watchdog: echter Erfolg (Frame/Capture) nach Reconnect verifiziert -> zurück in NORMAL.");
    }

    /// <summary>
    /// Manueller Reset aus LOCKED_FAULT (oder COOLDOWN), ausgelöst über IPC "camera.recovery.reset".
    /// </summary>
    public void ManualReset()
    {
        lock (_stateLock)
        {
            _state = CameraRecoveryState.Normal;
            _lastFaultReason = null;
        }

        TryDeleteRestartBreadcrumb();
        _forcedAttemptStreak = 0;
        _forceReconnectRequested = true;

        _log?.Warn("Watchdog: manueller Reset angefordert -> zurück in NORMAL, neuer SINGLE_RECOVERY-Versuch folgt im nächsten Tick.");
    }

    private bool IsLockedFaultAutoRetryDue()
    {
        lock (_stateLock)
        {
            if (_lockedFaultAutoRetryDone) return false;
            return DateTime.UtcNow - _lockedFaultSinceUtc >= LockedFaultAutoRetryDelay;
        }
    }

    // -----------------------------------------------------------------------------------
    // Restart-Breadcrumb
    // -----------------------------------------------------------------------------------

    [System.Runtime.Serialization.DataContract]
    private sealed class RestartBreadcrumb
    {
        [System.Runtime.Serialization.DataMember] public string? Serial { get; set; }
        [System.Runtime.Serialization.DataMember] public string? TimestampUtc { get; set; }
        [System.Runtime.Serialization.DataMember] public string? Reason { get; set; }
    }

    private static string BreadcrumbPath =>
        Path.Combine(AppContext.BaseDirectory, "camera_recovery_restart.json");

    private void LoadRestartBreadcrumbOnStartup()
    {
        try
        {
            var path = BreadcrumbPath;
            if (!File.Exists(path)) return;

            var crumb = JsonUtil.LoadFile<RestartBreadcrumb>(path);
            if (crumb == null || !DateTime.TryParse(crumb.TimestampUtc,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var ts))
            {
                TryDeleteRestartBreadcrumb();
                return;
            }

            if (DateTime.UtcNow - ts.ToUniversalTime() > RestartBreadcrumbValidFor)
            {
                TryDeleteRestartBreadcrumb();
                return;
            }

            _pendingRestartBreadcrumb = crumb;
            _log?.Warn("Watchdog: Restart-Breadcrumb gefunden (Neustart am " + crumb.TimestampUtc +
                ", Grund: " + crumb.Reason + "). Tritt das Problem erneut auf, wird direkt LOCKED_FAULT gesetzt.");
        }
        catch (Exception ex)
        {
            _log?.Warn("Watchdog: LoadRestartBreadcrumbOnStartup failed: " + ex.Message);
        }
    }

    private bool HasValidRestartBreadcrumb()
    {
        if (_pendingRestartBreadcrumb == null) return false;

        if (!DateTime.TryParse(_pendingRestartBreadcrumb.TimestampUtc,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var ts) ||
            DateTime.UtcNow - ts.ToUniversalTime() > RestartBreadcrumbValidFor)
        {
            _pendingRestartBreadcrumb = null;
            return false;
        }

        return true;
    }

    private void MaybeClearBreadcrumbAfterHealthyStartup()
    {
        if (_breadcrumbCleared || _pendingRestartBreadcrumb == null) return;

        if (DateTime.UtcNow - _watchdogStartedUtc < RestartBreadcrumbClearAfterHealthy)
            return;

        _breadcrumbCleared = true;
        _pendingRestartBreadcrumb = null;
        TryDeleteRestartBreadcrumb();
        _log?.Info("Watchdog: Worker läuft seit " + RestartBreadcrumbClearAfterHealthy.TotalMinutes +
            " min stabil nach automatischem Neustart -> Restart-Breadcrumb gelöscht.");
    }

    private void WriteRestartBreadcrumb(string reason)
    {
        try
        {
            var crumb = new RestartBreadcrumb
            {
                Serial = _host.GetStatusSnapshot()?.Serial,
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                Reason = reason
            };

            using var fs = File.Create(BreadcrumbPath);
            JsonUtil.WriteJson(fs, crumb);
        }
        catch (Exception ex)
        {
            _log?.Warn("Watchdog: WriteRestartBreadcrumb failed: " + ex.Message);
        }
    }

    private void TryDeleteRestartBreadcrumb()
    {
        try
        {
            var path = BreadcrumbPath;
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    // -----------------------------------------------------------------------------------
    // Reconnect-Ausführung
    // -----------------------------------------------------------------------------------

    /// <summary>
    /// hard=true: LiveView stoppen, erneut "gphoto2 --auto-detect" enumerieren (einzige Linux-
    /// Entsprechung eines Reconnects, KEIN gezielter PnP-/USB-Bus-Reset - siehe Klassendoc).
    /// verifyRealSuccess=true: "Kamera wieder in der Liste" allein zählt NICHT als Erfolg.
    /// </summary>
    private async Task<bool> AttemptReconnect(CancellationToken ct, bool hard, bool verifyRealSuccess = false)
    {
        if (Interlocked.Exchange(ref _reconnectInProgress, 1) == 1)
            return false;

        try
        {
            _log?.Info("Watchdog: attempting reconnect" + (hard ? " (hard, re-enumerating via gphoto2 --auto-detect)" : "") + "...");

            try { _host.StopLiveView(); } catch { }

            try
            {
                var refreshTask = _host.RefreshAsync();
                var winner = await Task.WhenAny(refreshTask, Task.Delay(TimeSpan.FromSeconds(8), ct)).ConfigureAwait(false);
                if (winner != refreshTask)
                    _log?.Warn("Watchdog: RefreshAsync timed out after 8s — USB device may be unresponsive.");
            }
            catch (Exception ex)
            {
                _log?.Warn("Watchdog: RefreshAsync failed: " + ex.Message);
            }

            if (!SafeHasCamera())
            {
                _consecutiveFailedAttempts++;
                if (hard) _forcedAttemptStreak++;
                _log?.Warn("Watchdog: still no camera.");

                if (_consecutiveFailedAttempts == HintAfterAttempts)
                {
                    _log?.Warn("Watchdog: keine Kamera gefunden nach " + _consecutiveFailedAttempts +
                        " Versuchen (~" + (int)(_consecutiveFailedAttempts * 2.5) + "s). " +
                        "Falls die Kamera eingesteckt ist, aber trotzdem nicht gefunden wird: " +
                        "sie ist evtl. ausgeschaltet, in einem schlechten USB-Zustand, oder der " +
                        "USB-Port/Hub antwortet nicht mehr -> Stromversorgung/Kabel prüfen.");
                }

                return false;
            }

            try
            {
                await _host.SelectCameraAsync(0).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Warn("Watchdog: SelectCamera(0) failed: " + ex.Message);
                if (hard) _forcedAttemptStreak++;
                return false;
            }

            _hadCamera = true;
            _consecutiveFailedAttempts = 0;
            _log?.Info("Watchdog: camera reconnected.");

            if (!_liveViewDesired)
            {
                if (!verifyRealSuccess)
                {
                    if (hard) _forcedAttemptStreak = 0;
                    return true;
                }

                _log?.Info("Watchdog: kein LiveView gewünscht -> Erfolgsverifikation reduziert auf 'Kamera neu ausgewählt' (best effort).");
                if (hard) _forcedAttemptStreak = 0;
                return true;
            }

            try
            {
                var framesBefore = _host.FrameHub.TotalFrames;
                _host.StartLiveView();
                _log?.Info("Watchdog: LiveView restore requested.");

                if (!verifyRealSuccess) return true;

                var gotFrame = await WaitForRealFrameAsync(framesBefore, RealSuccessWaitTimeout, ct).ConfigureAwait(false);
                if (gotFrame)
                {
                    _log?.Info("Watchdog: echtes LiveView-Frame nach Reconnect empfangen -> verifizierter Erfolg.");
                    return true;
                }

                _log?.Warn("Watchdog: LiveView wurde neu gestartet, aber innerhalb von " +
                    RealSuccessWaitTimeout.TotalSeconds + "s kam kein echtes Frame an -> kein verifizierter Erfolg.");
                if (hard) _forcedAttemptStreak++;
                return false;
            }
            catch (Exception ex)
            {
                if (hard) _forcedAttemptStreak++;
                _log?.Warn("Watchdog: LiveView restore failed: " + ex.Message);
                return false;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _reconnectInProgress, 0);
        }
    }

    private async Task<bool> WaitForRealFrameAsync(long framesBefore, TimeSpan timeout, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (ct.IsCancellationRequested) return false;
            if (_host.FrameHub.TotalFrames > framesBefore) return true;

            try { await Task.Delay(200, ct).ConfigureAwait(false); }
            catch { return false; }
        }

        return _host.FrameHub.TotalFrames > framesBefore;
    }

    public void Dispose()
    {
        try { _host.LiveView.Stuck -= OnLiveViewStuck; } catch { }

        try { _cts?.Cancel(); } catch { }
        try { _loopTask?.Wait(1500); } catch { }
        try { _cts?.Dispose(); } catch { }

        _cts = null;
        _loopTask = null;
    }
}
