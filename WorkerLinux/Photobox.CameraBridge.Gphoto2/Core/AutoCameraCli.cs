using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// Sucht mit gphoto2 und v4l2-ctl und leitet jeden Aufruf anhand des Ports an das passende
/// Backend weiter. DSLRs stehen zuerst, weil die automatische Auswahl Kamera 0 nimmt.
/// </summary>
public sealed class AutoCameraCli : ICameraCli
{
    private readonly ICameraCli _gphoto;
    private readonly ICameraCli _v4l2;
    private readonly RingLogger _log;

    public AutoCameraCli(ICameraCli gphoto, ICameraCli v4l2, RingLogger log)
    {
        _gphoto = gphoto;
        _v4l2 = v4l2;
        _log = log;
    }

    public static bool IsV4l2Port(string? port) => port != null && port.StartsWith("/dev/video", StringComparison.Ordinal);

    private ICameraCli For(string port) => IsV4l2Port(port) ? _v4l2 : _gphoto;

    public async Task<List<GphotoDevice>> AutoDetectAsync(CancellationToken ct)
    {
        // Parallel, damit sich die Suchzeiten nicht zum Refresh-Timeout addieren.
        var gphoto = DetectSafeAsync(_gphoto, "gphoto2", ct);
        var v4l2 = DetectSafeAsync(_v4l2, "v4l2-ctl", ct);

        var list = new List<GphotoDevice>(await gphoto.ConfigureAwait(false));
        list.AddRange(await v4l2.ConfigureAwait(false));
        return list;
    }

    private async Task<List<GphotoDevice>> DetectSafeAsync(ICameraCli cli, string tool, CancellationToken ct)
    {
        try { return await cli.AutoDetectAsync(ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _log.Warn($"Camera detection via {tool} failed: {ex.Message}");
            return new List<GphotoDevice>();
        }
    }

    public Task<string?> GetSummarySerialAsync(string port, CancellationToken ct) => For(port).GetSummarySerialAsync(port, ct);

    public Task<GphotoConfigValue?> GetConfigAsync(string port, string configName, CancellationToken ct) =>
        For(port).GetConfigAsync(port, configName, ct);

    public Task<GphotoResult> SetConfigAsync(string port, IReadOnlyDictionary<string, string> values, CancellationToken ct) =>
        For(port).SetConfigAsync(port, values, ct);

    public Task<GphotoResult> CaptureImageAndDownloadAsync(string port, string targetFile, TimeSpan timeout, CancellationToken ct) =>
        For(port).CaptureImageAndDownloadAsync(port, targetFile, timeout, ct);

    public Process StartLiveStream(string port) => For(port).StartLiveStream(port);

    public Task<(bool Ok, byte[] Data, string StdErr, int ExitCode)> CapturePreviewAsync(string port, CancellationToken ct) =>
        For(port).CapturePreviewAsync(port, ct);
}
