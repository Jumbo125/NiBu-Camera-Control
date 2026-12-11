using System;
using System.IO;

namespace Photobox.CameraBridge.Gphoto2.Core;

internal static class AppSettingsLoader
{
    public static AppSettings LoadOrDefault(string baseDir, RingLogger logger)
    {
        var path = Path.Combine(baseDir, "appsettings.json");
        try
        {
            if (File.Exists(path))
            {
                var cfg = JsonUtil.LoadFile<AppSettings>(path);
                logger.Info($"Loaded appsettings.json from {path}");
                return cfg ?? new AppSettings();
            }
            logger.Warn($"appsettings.json not found at {path}, using defaults.");
        }
        catch (Exception ex)
        {
            logger.Error("Failed to load appsettings.json, using defaults.", ex);
        }
        return new AppSettings();
    }

    /// <summary>
    /// Löst DefaultCaptureFolder relativ zu AppContext.BaseDirectory auf, falls kein
    /// absoluter Pfad angegeben ist (spec.md: "Relative lokale Pfade werden relativ zu
    /// AppContext.BaseDirectory aufgelöst").
    /// </summary>
    public static string ResolveCaptureFolder(AppSettings settings)
    {
        var folder = string.IsNullOrWhiteSpace(settings.DefaultCaptureFolder)
            ? "captures"
            : settings.DefaultCaptureFolder;

        return Path.IsPathRooted(folder) ? folder : Path.Combine(AppContext.BaseDirectory, folder);
    }
}
