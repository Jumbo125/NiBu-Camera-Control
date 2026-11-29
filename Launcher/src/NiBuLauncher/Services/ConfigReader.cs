using System.Text.Json;

namespace NiBuLauncher.Services;

public static class ConfigReader
{
    // caddy_php_port.json entfaellt. Der Caddy-Port kommt jetzt (PHP-frei) aus
    // launcher\caddy_port.json (von edit_ports.bat / Full Install erzeugt).
    public const int DefaultCaddyPort = 8050;
    public const int DefaultWatchdogPort = 8054;

    public static int ReadCaddyPort(string appBaseDir)
    {
        var path = Path.Combine(appBaseDir, "launcher", "caddy_port.json");
        if (!File.Exists(path))
            return DefaultCaddyPort;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            return TryGetInt(root, "CADDY_PORT")
                   ?? TryGetInt(root, "caddy_port")
                   ?? TryGetInt(root, "caddyPort")
                   ?? DefaultCaddyPort;
        }
        catch
        {
            return DefaultCaddyPort;
        }
    }

    public static int ReadBridgePort(string appBaseDir)
    {
        var path = Path.Combine(appBaseDir, "booth", "tools", "camerabridge", "APIServer", "ApiServer_settings.json");
        if (!File.Exists(path))
            return 8052;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        // Most likely: { "Bridge": { "Port": 8052, ... } } or { "Port": 8052 }
        var bridge = TryGetObject(root, "Bridge") ?? root;
        return TryGetInt(bridge, "Port") ?? TryGetInt(root, "Bridge.Port") ?? 8052;
    }

    public static int ReadPythonPort(string appBaseDir)
    {
        var root = TryReadServerConfig(appBaseDir);
        if (root is null)
            return 8053;

        return TryGetInt(root.Value, "Python_ServerPort")
               ?? TryGetInt(root.Value, "ServerPort")
               ?? TryGetInt(root.Value, "port")
               ?? 8053;
    }

    public static int ReadWatchdogPort(string appBaseDir)
    {
        var root = TryReadServerConfig(appBaseDir);
        if (root is null)
            return DefaultWatchdogPort;

        return TryGetInt(root.Value, "WatchdogPort") ?? DefaultWatchdogPort;
    }

    /// <summary>
    /// Prueft nur, ob ein AuthKey vorhanden und nicht leer ist. Gibt den Wert
    /// absichtlich NICHT zurueck, damit er nirgends versehentlich geloggt wird.
    /// </summary>
    public static bool HasNonEmptyAuthKey(string appBaseDir)
    {
        var root = TryReadServerConfig(appBaseDir);
        if (root is null)
            return false;

        foreach (var prop in root.Value.EnumerateObject())
        {
            if (prop.NameEquals("AuthKey") && prop.Value.ValueKind == JsonValueKind.String)
                return !string.IsNullOrWhiteSpace(prop.Value.GetString());
        }
        return false;
    }

    public static string ServerConfigPath(string appBaseDir) =>
        Path.Combine(appBaseDir, "booth", "tools", "python_portable", "server_config.json");

    private static JsonElement? TryReadServerConfig(string appBaseDir)
    {
        var path = ServerConfigPath(appBaseDir);
        if (!File.Exists(path))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement? TryGetObject(JsonElement root, string key)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.NameEquals(key) && prop.Value.ValueKind == JsonValueKind.Object)
                return prop.Value;
        }
        return null;
    }

    private static int? TryGetInt(JsonElement root, string key)
    {
        // Direct property
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.NameEquals(key))
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var n))
                    return n;
                if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out var s))
                    return s;
            }
        }

        // Optional dotted-path lookup like "Bridge.Port"
        if (key.Contains('.'))
        {
            var parts = key.Split('.', StringSplitOptions.RemoveEmptyEntries);
            JsonElement cur = root;
            foreach (var part in parts)
            {
                if (cur.ValueKind != JsonValueKind.Object) return null;
                if (!cur.TryGetProperty(part, out var next))
                    return null;
                cur = next;
            }
            if (cur.ValueKind == JsonValueKind.Number && cur.TryGetInt32(out var n))
                return n;
            if (cur.ValueKind == JsonValueKind.String && int.TryParse(cur.GetString(), out var s))
                return s;
        }

        return null;
    }
}
