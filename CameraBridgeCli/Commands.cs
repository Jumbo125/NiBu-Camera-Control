using System.Globalization;

namespace CameraBridgeCli;

/// <summary>Gemeinsamer Argument-Parsing-Helfer für alle Befehle (--flag <wert> Paare).</summary>
internal static class ArgParsing
{
    public static string RequireValue(List<string> args, ref int i, string optionName)
    {
        if (i + 1 >= args.Count)
            throw new CliArgumentException($"{optionName} benötigt einen Wert.");

        i++;
        return args[i];
    }
}

internal static class CaptureCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        string? filename = null;
        var overwriteFlag = false;
        var mode = "file";
        string? iso = null, shutter = null, whiteBalance = null, aperture = null;
        double? exposure = null;
        var liveviewAfter = false;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--filename": filename = ArgParsing.RequireValue(args, ref i, "--filename"); break;
                case "--overwrite": overwriteFlag = true; break;
                case "--mode": mode = ArgParsing.RequireValue(args, ref i, "--mode"); break;
                case "--iso": iso = ArgParsing.RequireValue(args, ref i, "--iso"); break;
                case "--shutter": shutter = ArgParsing.RequireValue(args, ref i, "--shutter"); break;
                case "--white-balance": whiteBalance = ArgParsing.RequireValue(args, ref i, "--white-balance"); break;
                case "--aperture": aperture = ArgParsing.RequireValue(args, ref i, "--aperture"); break;
                case "--exposure": exposure = ParseDouble(ArgParsing.RequireValue(args, ref i, "--exposure")); break;
                case "--liveview-after": liveviewAfter = true; break;
                default: throw new CliArgumentException($"Unbekannte Option für capture: {args[i]}");
            }
        }

        if (string.IsNullOrWhiteSpace(filename))
            throw new CliArgumentException("capture benötigt --filename <path>.");

        if (mode != "file" && mode != "jpeg")
            throw new CliArgumentException("--mode muss 'file' oder 'jpeg' sein.");

        // overwrite automatisch true, sobald --filename eine bestehende Datei referenziert
        // (siehe spec.md, Abschnitt 3 "capture"); --overwrite erzwingt es zusätzlich explizit.
        // Der Dateipfad im file-Modus gehört zum ApiServer und kann entfernt sein.
        // Nur der JPEG-Ausgabepfad gehört zum CLI und lässt sich lokal prüfen.
        var overwrite = overwriteFlag || (mode == "jpeg" && File.Exists(filename));

        var body = new Dictionary<string, object?>
        {
            ["mode"] = mode,
            ["path"] = filename,
            ["overwrite"] = overwrite,
            ["iso"] = iso,
            ["shutter"] = shutter,
            ["whiteBalance"] = whiteBalance,
            ["aperture"] = aperture,
            ["exposure"] = exposure,
            ["startLiveViewAfterCapture"] = liveviewAfter,
        };

        if (mode == "jpeg")
        {
            var bytes = await client.PostForBytesAsync("/api/capture", body);
            await File.WriteAllBytesAsync(filename, bytes);
            Console.WriteLine($"{{\n  \"ok\": true,\n  \"file\": {System.Text.Json.JsonSerializer.Serialize(filename)}\n}}");
            return ExitCodes.Success;
        }

        Console.WriteLine(await client.PostForJsonAsync("/api/capture", body));
        return ExitCodes.Success;
    }

    private static double ParseDouble(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
            throw new CliArgumentException($"--exposure erwartet eine Zahl, erhalten: '{value}'.");
        return result;
    }
}

internal static class LiveViewCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        if (args.Count != 1 || (args[0] != "start" && args[0] != "stop"))
            throw new CliArgumentException("liveview benötigt genau ein Argument: 'start' oder 'stop'.");

        var path = args[0] == "start" ? "/api/liveview/start" : "/api/liveview/stop";
        Console.WriteLine(await client.PostForTextAsync(path, null));
        return ExitCodes.Success;
    }
}

internal static class StatusCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        if (args.Count > 0)
            throw new CliArgumentException("status erwartet keine weiteren Argumente.");

        Console.WriteLine(await client.GetJsonAsync("/api/status"));
        return ExitCodes.Success;
    }
}

internal static class CamerasCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        if (args.Count > 0)
            throw new CliArgumentException("cameras erwartet keine weiteren Argumente.");

        Console.WriteLine(await client.GetJsonAsync("/api/cameras"));
        return ExitCodes.Success;
    }
}

internal static class SettingsCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        string? iso = null, shutter = null, whiteBalance = null;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--iso": iso = ArgParsing.RequireValue(args, ref i, "--iso"); break;
                case "--shutter": shutter = ArgParsing.RequireValue(args, ref i, "--shutter"); break;
                case "--white-balance": whiteBalance = ArgParsing.RequireValue(args, ref i, "--white-balance"); break;
                default: throw new CliArgumentException($"Unbekannte Option für settings: {args[i]}");
            }
        }

        if (iso == null && shutter == null && whiteBalance == null)
        {
            Console.WriteLine(await client.GetJsonAsync("/api/settings"));
            return ExitCodes.Success;
        }

        var body = new Dictionary<string, object?>
        {
            ["iso"] = iso,
            ["shutter"] = shutter,
            ["whiteBalance"] = whiteBalance,
        };
        Console.WriteLine(await client.PostForTextAsync("/api/settings", body));
        return ExitCodes.Success;
    }
}

internal static class RestartCommand
{
    public static async Task<int> RunAsync(BridgeClient client, List<string> args)
    {
        if (args.Count > 0)
            throw new CliArgumentException("restart erwartet keine weiteren Argumente.");

        Console.WriteLine(await client.PostForJsonAsync("/api/worker/restart", null));
        return ExitCodes.Success;
    }
}

internal static class WorkerCommand
{
    public static async Task<int> StatusAsync(BridgeClient client, List<string> args)
    {
        RequireNoArguments(args, "worker_status");
        Console.WriteLine(await client.GetJsonAsync("/api/worker/ping"));
        return ExitCodes.Success;
    }

    public static async Task<int> StartAsync(BridgeClient client, List<string> args)
    {
        RequireNoArguments(args, "worker_start");
        Console.WriteLine(await client.PostForJsonAsync("/api/worker/restart", null));
        return ExitCodes.Success;
    }

    public static async Task<int> RestartAsync(BridgeClient client, List<string> args)
    {
        RequireNoArguments(args, "worker_restart");
        Console.WriteLine(await client.PostForJsonAsync("/api/worker/restart", null));
        return ExitCodes.Success;
    }

    public static async Task<int> ShowDevicesAsync(BridgeClient client, List<string> args)
    {
        RequireNoArguments(args, "worker_show_devices");
        Console.WriteLine(await client.GetJsonAsync("/api/cameras"));
        return ExitCodes.Success;
    }

    public static async Task<int> SelectByIdAsync(BridgeClient client, List<string> args)
    {
        if (args.Count != 1 || !int.TryParse(args[0], out var id) || id < 0)
            throw new CliArgumentException("worker_select_device_id benötigt genau eine nicht-negative ID.");

        await client.PostForTextAsync($"/api/select?id={id}", null);
        WriteSelectionResult("id", id);
        return ExitCodes.Success;
    }

    public static async Task<int> SelectBySerialAsync(BridgeClient client, List<string> args)
    {
        if (args.Count != 1 || string.IsNullOrWhiteSpace(args[0]))
            throw new CliArgumentException("worker_select_device_serial benötigt genau eine Seriennummer.");

        var serial = args[0];
        await client.PostForTextAsync($"/api/select?serial={Uri.EscapeDataString(serial)}", null);
        WriteSelectionResult("serial", serial);
        return ExitCodes.Success;
    }

    private static void RequireNoArguments(List<string> args, string command)
    {
        if (args.Count > 0)
            throw new CliArgumentException($"{command} erwartet keine weiteren Argumente.");
    }

    // /api/select antwortet mit Text "ok". Die CLI gibt für beide Auswahlbefehle
    // stattdessen ein stabiles JSON-Objekt aus, damit Aufrufer es direkt parsen können.
    private static void WriteSelectionResult(string selectedBy, object value)
    {
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            ok = true,
            selectedBy,
            value,
        }));
    }
}
