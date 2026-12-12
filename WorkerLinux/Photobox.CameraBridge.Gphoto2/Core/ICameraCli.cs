using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>Kamerazugriff hinter GphotoCameraHost/LiveViewPump: gphoto2 (DSLR) oder V4L2 (Webcam).</summary>
public interface ICameraCli
{
    Task<List<GphotoDevice>> AutoDetectAsync(CancellationToken ct);
    Task<string?> GetSummarySerialAsync(string port, CancellationToken ct);
    Task<GphotoConfigValue?> GetConfigAsync(string port, string configName, CancellationToken ct);
    Task<GphotoResult> SetConfigAsync(string port, IReadOnlyDictionary<string, string> values, CancellationToken ct);
    Task<GphotoResult> CaptureImageAndDownloadAsync(string port, string targetFile, System.TimeSpan timeout, CancellationToken ct);

    /// <summary>Langlebiger Prozess, der JPEG-Frames fortlaufend auf stdout schreibt. Aufrufer beendet ihn.</summary>
    Process StartLiveStream(string port);

    Task<(bool Ok, byte[] Data, string StdErr, int ExitCode)> CapturePreviewAsync(string port, CancellationToken ct);
}
