namespace CameraBridgeCli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            var (url, apiKey, rest) = ParseGlobalOptions(args);

            if (rest.Count == 0 || rest[0] is "-h" or "--help" or "help")
            {
                PrintUsage();
                return rest.Count == 0 ? ExitCodes.InvalidArgs : ExitCodes.Success;
            }

            using var client = new BridgeClient(url, apiKey);
            var command = rest[0];
            var commandArgs = rest.GetRange(1, rest.Count - 1);

            return command switch
            {
                "capture" => await CaptureCommand.RunAsync(client, commandArgs),
                "liveview" => await LiveViewCommand.RunAsync(client, commandArgs),
                "status" => await StatusCommand.RunAsync(client, commandArgs),
                "cameras" => await CamerasCommand.RunAsync(client, commandArgs),
                "settings" => await SettingsCommand.RunAsync(client, commandArgs),
                "restart" => await RestartCommand.RunAsync(client, commandArgs),
                "worker_status" or "worker-status" => await WorkerCommand.StatusAsync(client, commandArgs),
                "worker_start" or "worker-start" => await WorkerCommand.StartAsync(client, commandArgs),
                "worker_restart" or "worker-restart" => await WorkerCommand.RestartAsync(client, commandArgs),
                "worker_show_devices" or "worker-show-devices" => await WorkerCommand.ShowDevicesAsync(client, commandArgs),
                "worker_select_device_id" or "worker-select-device-id" => await WorkerCommand.SelectByIdAsync(client, commandArgs),
                "worker_select_device_serial" or "worker-select-device-serial" => await WorkerCommand.SelectBySerialAsync(client, commandArgs),
                _ => throw new CliArgumentException($"Unbekannter Befehl: {command}"),
            };
        }
        catch (CliArgumentException ex)
        {
            WriteError("invalid_args", ex.Message);
            return ExitCodes.InvalidArgs;
        }
        catch (BridgeHttpException ex)
        {
            WriteError(ex.ExitCode == ExitCodes.Unauthorized ? "unauthorized" : "api_error", ex.Message);
            return ex.ExitCode;
        }
        catch (UriFormatException ex)
        {
            WriteError("invalid_url", $"Ungültige --url: {ex.Message}");
            return ExitCodes.InvalidArgs;
        }
        catch (TaskCanceledException ex)
        {
            WriteError("timeout", $"ApiServer nicht erreichbar (Timeout): {ex.Message}");
            return ExitCodes.ConnectionError;
        }
        catch (HttpRequestException ex)
        {
            WriteError("connection_error", $"ApiServer nicht erreichbar: {ex.Message}");
            return ExitCodes.ConnectionError;
        }
    }

    private static void WriteError(string code, string message)
    {
        Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            ok = false,
            error = new { code, message },
        }));
    }

    // --url/--api-key können an beliebiger Stelle in den Argumenten stehen; alles andere
    // bleibt für das Befehls-Parsing (Befehlsname + dessen eigene Optionen) übrig.
    private static (string Url, string? ApiKey, List<string> RestArgs) ParseGlobalOptions(string[] args)
    {
        var url = Environment.GetEnvironmentVariable("CAMERABRIDGE_URL") ?? "http://127.0.0.1:8052";
        var apiKey = Environment.GetEnvironmentVariable("CAMERABRIDGE_API_KEY");
        var argList = args.ToList();
        var rest = new List<string>();

        for (var i = 0; i < argList.Count; i++)
        {
            switch (argList[i])
            {
                case "--url": url = ArgParsing.RequireValue(argList, ref i, "--url"); break;
                case "--api-key": apiKey = ArgParsing.RequireValue(argList, ref i, "--api-key"); break;
                default: rest.Add(argList[i]); break;
            }
        }

        return (url, apiKey, rest);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            CameraBridgeCli.exe [--url <url>] [--api-key <key>] <befehl> [optionen]

            Befehle:
              capture --filename <path> [--overwrite] [--mode file|jpeg] [--iso <v>]
                       [--shutter <v>] [--white-balance <v>] [--aperture <v>]
                       [--exposure <v>] [--liveview-after]
              liveview start|stop
              status
              cameras
              settings [--iso <v>] [--shutter <v>] [--white-balance <v>]
              restart
              worker_status
              worker_start
              worker_restart
              worker_show_devices
              worker_select_device_id <id>
              worker_select_device_serial <seriennummer>

            Die Worker-Befehle sind auch mit Bindestrichen statt Unterstrichen gültig,
            z. B. worker-select-device-serial.

            Verbindung:
              --url <url>        Basis-URL des ApiServers (Default: http://127.0.0.1:8052,
                                  Env: CAMERABRIDGE_URL)
              --api-key <key>    Wird als X-Api-Key-Header gesendet (Env: CAMERABRIDGE_API_KEY)
            """);
    }
}
