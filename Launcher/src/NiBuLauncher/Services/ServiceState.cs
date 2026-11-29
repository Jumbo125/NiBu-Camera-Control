namespace NiBuLauncher.Services;

public readonly record struct ServiceState(bool ProcessRunning, bool HealthOk, string? Details = null);

public sealed record StatusSnapshot(
    ServiceState Caddy,
    ServiceState Bridge,
    ServiceState Python,
    ServiceState PyWatchdog
);
