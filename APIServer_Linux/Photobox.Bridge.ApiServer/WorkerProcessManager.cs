// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (c) 2026 Andreas Rottmann
//
// Starts the locally deployed camera worker with a portable executable path.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Serilog;

namespace Photobox.Bridge.ApiServer;

public sealed class WorkerProcessManager
{
    private readonly WorkerSettings _w;
    private readonly Serilog.ILogger _log = Log.ForContext<WorkerProcessManager>();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private DateTime _lastStartAttemptUtc = DateTime.MinValue;

    public WorkerProcessManager(IOptions<WorkerSettings> w) => _w = w.Value;

    public async Task<(bool ok, string? error)> EnsureStartedAsync(string reason, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastStartAttemptUtc).TotalMilliseconds < _w.StartCooldownMs)
            return (false, "cooldown");

        await _startGate.WaitAsync(ct);
        try
        {
            now = DateTime.UtcNow;
            if ((now - _lastStartAttemptUtc).TotalMilliseconds < _w.StartCooldownMs)
                return (false, "cooldown");

            _lastStartAttemptUtc = now;

            if (!TryResolveLocalExecutablePath(_w.ExePath, out var executablePath, out var pathError))
            {
                _log.Error("Worker start skipped: {Error}. Reason={Reason}", pathError, reason);
                try { Console.WriteLine($"[Worker] start skipped: {pathError}. Reason={reason}"); } catch { }
                return (false, pathError);
            }

            if (!File.Exists(executablePath))
            {
                _log.Error("Worker start skipped: executable not found: {Exe}. Reason={Reason}", executablePath, reason);
                try { Console.WriteLine($"[Worker] start skipped: executable not found: {executablePath}. Reason={reason}"); } catch { }
                return (false, "worker_exe_not_found");
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = executablePath,
                    Arguments = _w.Args ?? "",
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
                };

                _log.Information(
                    "Starting local worker. Reason={Reason} Exe={Exe} Args={Args}",
                    reason,
                    executablePath,
                    _w.Args ?? "");
                try { Console.WriteLine($"[Worker] Starting. Reason={reason} Exe={executablePath} Args={_w.Args ?? ""}"); } catch { }

                Process.Start(psi);
                return (true, null);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Worker start failed. Reason={Reason}", reason);
                try { Console.WriteLine($"[Worker] start failed: {ex.Message}"); } catch { }
                return (false, ex.Message);
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    public (bool ok, string? error) Restart() =>
        EnsureStartedAsync("manual_restart", CancellationToken.None).GetAwaiter().GetResult();

    private static bool TryResolveLocalExecutablePath(
        string? configuredPath,
        out string executablePath,
        out string error)
    {
        executablePath = "";
        error = "";

        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            error = "worker_exe_path_missing";
            return false;
        }

        var candidate = configuredPath.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile
                || (!string.IsNullOrWhiteSpace(uri.Host)
                    && !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                error = "worker_exe_must_be_local";
                return false;
            }

            candidate = uri.LocalPath;
        }

        try
        {
            executablePath = Path.GetFullPath(candidate, AppContext.BaseDirectory);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "worker_exe_path_invalid";
            return false;
        }
    }
}
