using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// Fachliches Äquivalent zu Worker/Photobox.CameraBridge/Core/LiveViewPump.cs (siehe
/// WorkerLinux/plan.md Abschnitt 2 + 3). gphoto2 bietet kein echtes Video-Streaming-API; dies
/// ist - wie im Windows-Original - ein wiederholter Preview-Capture-Poll-Loop, kein
/// Funktionsverlust (siehe Worker/Convert_toLinux_Worker.md, Abschnitt LiveView).
///
/// Primärer Pfad: "gphoto2 --capture-movie --stdout" (langlebiger Prozess, MJPEG-artiger
/// Bytestrom, Frames per SOI/EOI 0xFFD8/0xFFD9 getrennt). Fallback: wiederholte
/// "--capture-preview --filename -"-Einzelaufrufe, falls --capture-movie von Kamera/Treiber
/// nicht unterstützt wird (siehe DetectMovieSupportFailure).
/// </summary>
public sealed class GphotoLiveViewPump
{
    private readonly GphotoCli _cli;
    private readonly RingLogger _log;
    private readonly AppSettings _settings;

    private CancellationTokenSource? _cts;
    private Task? _task;

    private int _targetFps;
    private int _consecutiveRestartFailures;
    private const int StuckAfterFailures = 5;

    private const int MaxBufferBytes = 20 * 1024 * 1024;
    private static readonly TimeSpan MovieStartupGrace = TimeSpan.FromSeconds(5);

    public event Action? Stuck;

    public bool IsRunning => _task != null && !_task.IsCompleted;

    public int TargetFps
    {
        get => ClampFps(Volatile.Read(ref _targetFps));
    }

    public GphotoLiveViewPump(GphotoCli cli, RingLogger log, AppSettings settings)
    {
        _cli = cli;
        _log = log;
        _settings = settings;
        Volatile.Write(ref _targetFps, ClampFps(settings?.LiveViewFps ?? 20));
    }

    public void SetTargetFps(int fps)
    {
        fps = ClampFps(fps);
        Volatile.Write(ref _targetFps, fps);
        _log.Info("LiveView target fps set to " + fps);
    }

    public void Start(GphotoDevice device, FrameHub hub)
    {
        if (device == null) throw new ArgumentNullException(nameof(device));
        if (hub == null) throw new ArgumentNullException(nameof(hub));
        if (IsRunning) return;

        _hub = hub;

        // Fehlerzähler bewusst NICHT hier zurücksetzen (siehe Windows-Original LiveViewPump.Start):
        // bei dauerhaft blockierter Kamera muss die Schwelle über mehrere Start()-Aufrufe hinweg
        // erreichbar bleiben, sonst wird Stuck nie ausgelöst.

        var cts = new CancellationTokenSource();
        _cts = cts;
        _task = Task.Run(() => RunLoop(device, cts.Token));

        _task.ContinueWith(t =>
        {
            var ex = t.Exception?.Flatten().InnerException ?? t.Exception;
            _log.Error("GphotoLiveViewPump: RunLoop task faulted", ex);
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        try { _cts?.Cancel(); } catch { }

        var t = _task;
        _task = null;
        _cts = null;

        if (t == null) return;

        var to = timeout ?? TimeSpan.FromSeconds(5);
        try
        {
            var completed = await Task.WhenAny(t, Task.Delay(to)).ConfigureAwait(false);
            if (completed != t)
                _log.Warn("GphotoLiveViewPump stop timed out; continuing anyway.");
        }
        catch { }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
    }

    private FrameHub? _hub;

    private async Task RunLoop(GphotoDevice device, CancellationToken ct)
    {
        _log.Info($"GphotoLiveViewPump starting (fps={TargetFps}, port={device.Port})");

        var useMovieStream = true;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (useMovieStream)
                {
                    var ok = await RunMovieStreamOnceAsync(device, ct).ConfigureAwait(false);
                    if (!ok.Supported)
                    {
                        _log.Warn("GphotoLiveViewPump: --capture-movie not supported by this camera/driver, falling back to --capture-preview polling.");
                        useMovieStream = false;
                        continue;
                    }

                    if (!ok.AnyFrame)
                        NoteFailureAndMaybeRaiseStuck("movie-stream produced no frames");
                    else if (_consecutiveRestartFailures != 0)
                        Volatile.Write(ref _consecutiveRestartFailures, 0);
                }
                else
                {
                    await RunPreviewPollOnceAsync(device, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                NoteFailureAndMaybeRaiseStuck("loop error: " + ex.Message, ex);
            }

            if (ct.IsCancellationRequested) break;

            // Kurze Pause zwischen Neustarts/Einzelpolls, damit ein wedged Gerät nicht im
            // Ultra-Tight-Loop angerannt wird.
            try { await Task.Delay(ComputeRetryDelayMs(), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }

        _log.Info("GphotoLiveViewPump stopped.");
    }

    private int ComputeRetryDelayMs()
    {
        var fps = TargetFps;
        var basePeriod = (int)(1000.0 / fps);
        return Math.Max(basePeriod, 50);
    }

    private void NoteFailureAndMaybeRaiseStuck(string reason, Exception? ex = null)
    {
        var failures = Interlocked.Increment(ref _consecutiveRestartFailures);
        _log.Warn($"GphotoLiveViewPump: {reason} (attempt {failures}/{StuckAfterFailures})");

        if (failures >= StuckAfterFailures)
        {
            _log.Error($"GphotoLiveViewPump: {failures}x in Folge kein Fortschritt - Kamera scheint blockiert (z.B. gphoto2 'Device busy'). Fordere harten Reconnect an.", ex);
            try { Stuck?.Invoke(); }
            catch (Exception hEx) { _log.Warn("GphotoLiveViewPump: Stuck-Handler warf Exception: " + hEx.Message); }
        }
    }

    // -----------------------------------------------------------------------------------
    // Primärer Pfad: --capture-movie --stdout
    // -----------------------------------------------------------------------------------

    private async Task<(bool Supported, bool AnyFrame)> RunMovieStreamOnceAsync(GphotoDevice device, CancellationToken ct)
    {
        Process process;
        try
        {
            process = _cli.StartLongRunning(new[] { "--port", device.Port, "--capture-movie", "--stdout" });
        }
        catch (Exception ex)
        {
            _log.Warn("GphotoLiveViewPump: failed to start --capture-movie process: " + ex.Message);
            return (false, false);
        }

        using var _ = process;
        var stream = process.StandardOutput.BaseStream;

        var buffer = new byte[64 * 1024];
        var accumulator = new MemoryStream();
        var gotAnyFrame = false;
        var sw = Stopwatch.StartNew();
        var lastFrameAt = TimeSpan.Zero;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            while (!linked.IsCancellationRequested)
            {
                Task<int> readTask;
                try
                {
                    readTask = stream.ReadAsync(buffer, 0, buffer.Length, linked.Token).AsTask();
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                var graceOrWatchdog = gotAnyFrame
                    ? TimeSpan.FromSeconds(2)
                    : MovieStartupGrace;

                var timeoutTask = Task.Delay(graceOrWatchdog, linked.Token);
                var winner = await Task.WhenAny(readTask, timeoutTask).ConfigureAwait(false);

                if (winner == timeoutTask)
                {
                    if (!gotAnyFrame)
                    {
                        // Kein einziges Frame innerhalb der Startup-Grace -> Kamera/Treiber
                        // unterstützt --capture-movie wahrscheinlich nicht (oder ist busy).
                        TryKill(process);
                        var exitedFast = process.HasExited;
                        return (Supported: !exitedFast, AnyFrame: false);
                    }

                    _log.Warn("GphotoLiveViewPump: no frames for >2s on movie-stream, restarting stream process.");
                    TryKill(process);
                    return (true, gotAnyFrame);
                }

                int n;
                try { n = await readTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (IOException) { break; }

                if (n <= 0)
                {
                    // Prozess hat stdout geschlossen (z.B. Fehler/Exit).
                    break;
                }

                accumulator.Write(buffer, 0, n);
                ExtractFrames(accumulator, ref gotAnyFrame);
                if (gotAnyFrame) lastFrameAt = sw.Elapsed;
            }
        }
        finally
        {
            TryKill(process);
        }

        return (true, gotAnyFrame);
    }

    private void ExtractFrames(MemoryStream accumulator, ref bool gotAnyFrame)
    {
        var buf = accumulator.GetBuffer();
        var len = (int)accumulator.Length;

        int searchFrom = 0;
        int consumedUpTo = 0;

        while (true)
        {
            int soi = IndexOfMarker(buf, searchFrom, len, 0xFF, 0xD8);
            if (soi < 0) break;

            int eoi = IndexOfMarker(buf, soi + 2, len, 0xFF, 0xD9);
            if (eoi < 0) break;

            var frameLen = eoi + 2 - soi;
            var frame = new byte[frameLen];
            Buffer.BlockCopy(buf, soi, frame, 0, frameLen);

            _hub?.Update(frame);
            gotAnyFrame = true;

            consumedUpTo = eoi + 2;
            searchFrom = consumedUpTo;
        }

        if (consumedUpTo > 0)
        {
            var remaining = len - consumedUpTo;
            if (remaining > 0)
            {
                var tmp = new byte[remaining];
                Buffer.BlockCopy(buf, consumedUpTo, tmp, 0, remaining);
                accumulator.SetLength(0);
                accumulator.Position = 0;
                accumulator.Write(tmp, 0, remaining);
            }
            else
            {
                accumulator.SetLength(0);
                accumulator.Position = 0;
            }
        }
        else if (len > MaxBufferBytes)
        {
            // Kein Frame gefunden und Puffer wird riesig -> kein gültiger MJPEG-Strom, verwerfen.
            accumulator.SetLength(0);
            accumulator.Position = 0;
        }
    }

    private static int IndexOfMarker(byte[] buf, int from, int len, byte a, byte b)
    {
        for (int i = Math.Max(0, from); i < len - 1; i++)
        {
            if (buf[i] == a && buf[i + 1] == b) return i;
        }
        return -1;
    }

    private static void TryKill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }

    // -----------------------------------------------------------------------------------
    // Fallback: wiederholte --capture-preview --filename - Einzelaufrufe
    // -----------------------------------------------------------------------------------

    private async Task RunPreviewPollOnceAsync(GphotoDevice device, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        var (ok, data, stdErr, _) = await _cli.RunBinaryAsync(
            new[] { "--port", device.Port, "--capture-preview", "--filename", "-" },
            TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);

        if (ok && data.Length > 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            _hub?.Update(data);
            if (_consecutiveRestartFailures != 0)
                Volatile.Write(ref _consecutiveRestartFailures, 0);
        }
        else
        {
            NoteFailureAndMaybeRaiseStuck("capture-preview failed/empty: " + stdErr);
        }

        var framePeriod = TimeSpan.FromMilliseconds(1000.0 / TargetFps);
        var remaining = framePeriod - sw.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            try { await Task.Delay(remaining, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    private static int ClampFps(int fps)
    {
        if (fps < 1) fps = 1;
        if (fps > 60) fps = 60;
        return fps;
    }
}
