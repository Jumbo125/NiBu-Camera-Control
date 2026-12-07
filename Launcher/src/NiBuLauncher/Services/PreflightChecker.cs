using System.Text.Json;

namespace NiBuLauncher.Services;

/// <summary>
/// Prueft vor dem Start der Backend-Scripts, ob alle fuer das Python/Caddy-Setup
/// benoetigten Dateien vorhanden und server_config.json plausibel ist.
/// Es gibt keine PHP-Pruefungen mehr (php-cgi.exe/php.ini/Port 8051 entfallen).
/// </summary>
public static class PreflightChecker
{
    public static List<string> CheckBeforeStart(string appBaseDir)
    {
        var errors = new List<string>();

        string Full(string rel) => Path.Combine(appBaseDir, rel);

        var caddyExe = Full("caddy_windows_amd64.exe");
        var caddyFile = Full(Path.Combine("Caddy", "Caddyfile"));
        var pyExe = Full(Path.Combine("booth", "tools", "python_portable", "python.exe"));
        var pyServer = Full(Path.Combine("booth", "tools", "python_portable", "python_server.py"));
        var watchdogServer = Full(Path.Combine("booth", "tools", "python_portable", "watchdog_server.py"));
        var serverConfig = ConfigReader.ServerConfigPath(appBaseDir);

        if (!File.Exists(caddyExe))
            errors.Add($"Caddy fehlt: {caddyExe}");

        if (!File.Exists(caddyFile))
            errors.Add($"Caddyfile fehlt: {caddyFile}");

        if (!File.Exists(pyExe))
            errors.Add($"Python fehlt: {pyExe}");

        if (!File.Exists(pyServer))
            errors.Add($"Python-Hauptserver fehlt: {pyServer}");

        if (!File.Exists(watchdogServer))
            errors.Add($"Python-Rescue-Server fehlt: {watchdogServer}");

        if (!File.Exists(serverConfig))
        {
            errors.Add($"server_config.json fehlt: {serverConfig}");
            return errors;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(serverConfig));
            var root = doc.RootElement;

            if (!TryGetValidPort(root, "Python_ServerPort"))
                errors.Add("Python_ServerPort fehlt oder ist ungültig in server_config.json.");

            if (!TryGetValidPort(root, "WatchdogPort"))
                errors.Add("WatchdogPort fehlt oder ist ungültig in server_config.json.");

            if (!HasNonEmptyAuthKey(root))
                errors.Add("AuthKey für den Rescue-Server fehlt in server_config.json.");
        }
        catch (JsonException ex)
        {
            errors.Add($"server_config.json ist kein gültiges JSON: {ex.Message}");
        }

        return errors;
    }

    private static bool TryGetValidPort(JsonElement root, string key)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (!prop.NameEquals(key)) continue;

            int value;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out value))
                return value is > 0 and <= 65535;

            if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out value))
                return value is > 0 and <= 65535;

            return false;
        }
        return false;
    }

    private static bool HasNonEmptyAuthKey(JsonElement root)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.NameEquals("AuthKey") && prop.Value.ValueKind == JsonValueKind.String)
                return !string.IsNullOrWhiteSpace(prop.Value.GetString());
        }
        return false;
    }
}
