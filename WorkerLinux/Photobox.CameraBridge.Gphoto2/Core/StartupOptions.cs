using System;

namespace Photobox.CameraBridge.Gphoto2.Core;

/// <summary>
/// Linux-Äquivalent von Worker/Photobox.CameraBridge/Core/StartupOptions.cs. "--headless"
/// unterdrückt die Qt-Oberfläche, Tray-Flags werden akzeptiert, aber als no-op ignoriert.
/// </summary>
public sealed class StartupOptions
{
    public bool AutoRefresh { get; set; } = true;

    public bool AutoSelectCamera { get; set; } = true;
    public int? AutoSelectCameraId { get; set; }
    public string? AutoSelectCameraSerial { get; set; }

    public bool AutoStartLiveView { get; set; }

    public int? LiveViewFps { get; set; }

    public bool OneInstance { get; set; }

    /// <summary>Ohne dieses Flag wird bei vorhandenem Display die Oberfläche gestartet.</summary>
    public bool Headless { get; set; }

    public static StartupOptions Parse(string[]? args, RingLogger? log = null)
    {
        var o = new StartupOptions();
        if (args == null) return o;

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var a = raw.Trim();

            if (Eq(a, "--headless") || Eq(a, "--no-ui")) { o.Headless = true; continue; }

            // Tray gibt es auf Linux nicht; die Flags sind no-op, aber nicht "unknown".
            if (Eq(a, "--tray") || Eq(a, "--no-tray")) continue;

            if (Eq(a, "--no-auto-refresh") || Eq(a, "--no-refresh")) { o.AutoRefresh = false; continue; }
            if (Eq(a, "--auto-refresh") || Eq(a, "--refresh")) { o.AutoRefresh = true; continue; }

            if (Eq(a, "--no-auto-select") || Eq(a, "--no-select"))
            {
                o.AutoSelectCamera = false;
                o.AutoSelectCameraId = null;
                o.AutoSelectCameraSerial = null;
                continue;
            }

            if (Eq(a, "--auto-select") || Eq(a, "--select")) { o.AutoSelectCamera = true; continue; }

            if (TryValue(a, "--serial=", out var serial))
            {
                o.AutoSelectCamera = true;
                o.AutoSelectCameraSerial = serial;
                continue;
            }

            if (TryInt(a, "--select=", out var id) || TryInt(a, "--camera=", out id))
            {
                o.AutoSelectCamera = true;
                o.AutoSelectCameraId = id;
                continue;
            }

            if (Eq(a, "--auto-liveview") || Eq(a, "--liveview")) { o.AutoStartLiveView = true; continue; }
            if (Eq(a, "--no-auto-liveview") || Eq(a, "--no-liveview")) { o.AutoStartLiveView = false; continue; }

            if (TryInt(a, "--fps=", out var fps))
            {
                o.LiveViewFps = fps;
                continue;
            }

            if (Eq(a, "--one-instance") || Eq(a, "--single-instance")) { o.OneInstance = true; continue; }

            log?.Warn("Unknown arg ignored: " + a);
        }

        return o;
    }

    private static bool Eq(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool TryInt(string a, string prefix, out int value)
    {
        value = 0;
        if (!a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        return int.TryParse(a.Substring(prefix.Length).Trim(), out value);
    }

    private static bool TryValue(string a, string prefix, out string value)
    {
        value = "";
        if (!a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        value = a.Substring(prefix.Length).Trim();
        return true;
    }
}
