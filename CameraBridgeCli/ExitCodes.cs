namespace CameraBridgeCli;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int ApiError = 1;
    public const int InvalidArgs = 2;
    public const int ConnectionError = 3;
    public const int Unauthorized = 4;
}

/// <summary>Fehlerhafte/fehlende CLI-Argumente (führt zu ExitCodes.InvalidArgs).</summary>
internal sealed class CliArgumentException(string message) : Exception(message);

/// <summary>Fehlerantwort vom ApiServer (4xx/5xx), bereits auf den passenden Exit Code gemappt.</summary>
internal sealed class BridgeHttpException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}
