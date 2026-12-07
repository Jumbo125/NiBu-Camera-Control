using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace NiBuLauncher.Services;

public sealed class StatusChecker
{
    private readonly string _baseDir;
    private readonly LauncherConfig _config;

    public StatusChecker(string baseDir)
    {
        _baseDir = baseDir;
        _config = ReadLauncherConfig();
    }

    public async Task<StatusSnapshot> GetSnapshotAsync()
    {
        var caddyPort = ConfigReader.ReadCaddyPort(_baseDir);
        var bridgePort = ConfigReader.ReadBridgePort(_baseDir);
        var pythonPort = ConfigReader.ReadPythonPort(_baseDir);
        var watchdogPort = ConfigReader.ReadWatchdogPort(_baseDir);

        var caddy = await CheckHttpAsync(
            "caddy_windows_amd64.exe",
            $"http://127.0.0.1:{caddyPort}/watchdog/_health.txt",
            HealthExpectation.PlainOkText,
            timeoutMs: _config.CaddyTimeoutMs);

        var bridge = await CheckHttpAsync(
            "Photobox.Bridge.ApiServer.exe",
            $"http://127.0.0.1:{bridgePort}/api/status",
            HealthExpectation.AnySuccess,
            timeoutMs: _config.BridgeTimeoutMs);

        // Python-Hauptserver wird ueber Caddys Reverse-Proxy geprueft, nicht
        // direkt gegen den Python-Port (so wie die App ihn im Betrieb auch anspricht).
        var py = await CheckHttpAsync(
            "python.exe",
            $"http://127.0.0.1:{caddyPort}/pyapi/ping",
            HealthExpectation.JsonOkTrue,
            timeoutMs: _config.PythonTimeoutMs,
            unreachableMessage: "Python-API ist nach dem Start nicht erreichbar: /pyapi/ping.");

        // Python-Rescue-/Watchdog-Server wird direkt angesprochen (unabhaengig von Caddy),
        // genau wie es seinen Zweck als unabhaengiger Begleitprozess erfordert.
        var watchdog = await CheckHttpAsync(
            "python.exe",
            $"http://127.0.0.1:{watchdogPort}/ping",
            HealthExpectation.JsonOkTrue,
            timeoutMs: _config.WatchdogTimeoutMs,
            unreachableMessage: "Python-Rescue-Server ist nicht erreichbar: /ping.");

        return new StatusSnapshot(caddy, bridge, py, watchdog);
    }

    private static bool IsProcessRunning(string exeName)
    {
        var name = Path.GetFileNameWithoutExtension(exeName).ToLowerInvariant();

        // tolerate python/pythonw mismatch
        if (name == "python")
            return Process.GetProcessesByName("python").Any() ||
                   Process.GetProcessesByName("pythonw").Any();

        if (name == "pythonw")
            return Process.GetProcessesByName("pythonw").Any() ||
                   Process.GetProcessesByName("python").Any();

        return Process.GetProcessesByName(name).Any();
    }

    private enum HealthExpectation
    {
        /// <summary>Antwort-Body enthaelt "OK" (z.B. Caddys statische _health.txt).</summary>
        PlainOkText,
        /// <summary>Antwort-Body ist JSON mit {"ok": true} (Python-Endpunkte).</summary>
        JsonOkTrue,
        /// <summary>Jeder 2xx-Status gilt als gesund.</summary>
        AnySuccess,
    }

    private static async Task<ServiceState> CheckHttpAsync(
        string processExe,
        string url,
        HealthExpectation expectation,
        int timeoutMs,
        string? unreachableMessage = null)
    {
        var proc = IsProcessRunning(processExe);

        try
        {
            using var http = new HttpClient
            {
                Timeout = TimeSpan.FromMilliseconds(timeoutMs)
            };

            var resp = await http.GetAsync(url);
            var body = (await resp.Content.ReadAsStringAsync()).Trim();

            bool ok;
            if (!resp.IsSuccessStatusCode)
            {
                ok = false;
            }
            else
            {
                ok = expectation switch
                {
                    HealthExpectation.PlainOkText => body.Contains("OK", StringComparison.OrdinalIgnoreCase),
                    HealthExpectation.JsonOkTrue => IsJsonOkTrue(body),
                    HealthExpectation.AnySuccess => true,
                    _ => false,
                };
            }

            var details = ok
                ? null
                : unreachableMessage is null
                    ? $"{url} -> {(int)resp.StatusCode} {resp.ReasonPhrase} | {body}"
                    : $"{unreachableMessage} ({url} -> {(int)resp.StatusCode} {resp.ReasonPhrase} | {body})";

            return new ServiceState(proc, ok, details);
        }
        catch (Exception ex)
        {
            var details = unreachableMessage is null
                ? $"{url} -> {ex.Message}"
                : $"{unreachableMessage} ({url} -> {ex.Message})";
            return new ServiceState(proc, false, details);
        }
    }

    private static bool IsJsonOkTrue(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("ok", out var ok) &&
                   ok.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private LauncherConfig ReadLauncherConfig()
    {
        var path = Path.Combine(_baseDir, "launcher", "launcher_config.ini");
        if (!File.Exists(path))
            return new LauncherConfig();

        try
        {
            var data = ParseIni(path);

            return new LauncherConfig
            {
                StatusIntervalMs = GetInt(data, "watchdog", "status_interval_ms", 5000),
                CaddyTimeoutMs = GetInt(data, "timeouts", "caddy_ms", 1200),
                WatchdogTimeoutMs = GetInt(data, "timeouts", "watchdog_ms", 1200),
                BridgeTimeoutMs = GetInt(data, "timeouts", "bridge_ms", 5000),
                PythonTimeoutMs = GetInt(data, "timeouts", "python_ms", 2000)
            };
        }
        catch
        {
            return new LauncherConfig();
        }
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIni(string path)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var currentSection = "";

        foreach (var rawLine in File.ReadAllLines(path))
        {
            var line = rawLine.Trim();

            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith(";") || line.StartsWith("#"))
                continue;

            if (line.StartsWith("[") && line.EndsWith("]"))
            {
                currentSection = line[1..^1].Trim();

                if (!result.ContainsKey(currentSection))
                    result[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                continue;
            }

            var idx = line.IndexOf('=');
            if (idx <= 0)
                continue;

            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();

            if (!result.ContainsKey(currentSection))
                result[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            result[currentSection][key] = value;
        }

        return result;
    }

    private static int GetInt(
        Dictionary<string, Dictionary<string, string>> data,
        string section,
        string key,
        int fallback)
    {
        if (data.TryGetValue(section, out var sec) &&
            sec.TryGetValue(key, out var raw) &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        return fallback;
    }

    private sealed class LauncherConfig
    {
        public int StatusIntervalMs { get; init; } = 5000;
        public int CaddyTimeoutMs { get; init; } = 1200;
        public int WatchdogTimeoutMs { get; init; } = 1200;
        public int BridgeTimeoutMs { get; init; } = 5000;
        public int PythonTimeoutMs { get; init; } = 2000;
    }
}
