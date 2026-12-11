using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Photobox.Bridge.Shared;

namespace Photobox.CameraBridge.Gphoto2.Ipc;

/// <summary>
/// net8.0-native Kopie von Worker/Photobox.Bridge.WorkerIpc/IBridgeWorker.cs (siehe
/// WorkerLinux/plan.md Abschnitt 0 zur Begründung: APIServer und Worker laufen immer
/// paarweise auf demselben OS, daher kein Laufzeitgrund, die net48-Bibliothek um ein
/// net8.0-Target zu erweitern - fachlich 1:1 identisch).
/// </summary>
public interface IBridgeWorker
{
    Task<WorkerStatusDto> GetStatusAsync(CancellationToken ct);
    Task<List<CameraInfoDto>> GetCamerasAsync(CancellationToken ct);

    Task<bool> SelectCameraAsync(SelectRequestDto req, CancellationToken ct);
    Task RefreshAsync(RefreshRequestDto req, CancellationToken ct);

    Task StartLiveViewAsync(CancellationToken ct);
    Task StopLiveViewAsync(CancellationToken ct);

    Task<int> GetLiveViewFpsAsync(CancellationToken ct);
    Task SetLiveViewFpsAsync(int fps, CancellationToken ct);

    Task<CameraSettingsDto?> GetSettingsAsync(CancellationToken ct);
    Task<bool> SetSettingsAsync(CameraSettingsDtoPartial patch, CancellationToken ct);

    Task<CaptureFileResultDto> CaptureToFileAsync(CaptureRequestDto req, CancellationToken ct);
    Task<byte[]> CaptureJpegAsync(CaptureRequestDto req, CancellationToken ct);

    Task<WatchdogDto> GetWatchdogAsync(CancellationToken ct);
    Task<WatchdogDto> SetWatchdogAsync(bool enabled, CancellationToken ct);

    /// <summary>
    /// Manueller Reset aus LOCKED_FAULT zurück nach SINGLE_RECOVERY (siehe
    /// CAMERA_RECOVERY_CIRCUIT_BREAKER.md). Kein Effekt, falls der Circuit Breaker aktuell
    /// nicht im Fehlerzustand ist.
    /// </summary>
    Task<OkDto> ResetCameraRecoveryAsync(CancellationToken ct);

    /// <summary>
    /// Wait until a frame newer than lastSeq is available or timeout triggers.
    /// Return seq + optional jpeg (base64 is added by IPC layer).
    /// </summary>
    Task<(long Seq, byte[]? Jpeg, string? LastFrameUtc)> WaitNextFrameAsync(long lastSeq, int timeoutMs, CancellationToken ct);
}
