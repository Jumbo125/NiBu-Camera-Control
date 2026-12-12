// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (c) 2026 Andreas Rottmann
//
// Einstieg point for the cross-platform API server.
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Photobox.Bridge.ApiServer;

public static partial class Program
{
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly object Gate = new();
    private static WebApplication? _app;
    private static string[] _args = Array.Empty<string>();

    private static Mutex? _oneInstanceMutex;
    private static EventWaitHandle? _replaceEvent;
    private static bool _ownsMutex;
    private static int _exitInProgress;

    private static string _mutexNameUsed = "";
    private static string _eventNameUsed = "";

    // Portable names: no Windows Global/Local namespace is required on Linux.
    private const string OneInstanceMutexName = "Photobox.CameraBridge.ApiServer.Mutex";
    private const string ReplaceEventName = "Photobox.CameraBridge.ApiServer.Replace";

    public static async Task Main(string[] args)
    {
        _args = args ?? Array.Empty<string>();
        InitializeSingleInstanceOrReplace(_args);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var msg = e.ExceptionObject?.ToString() ?? "Unhandled exception";
            try { Console.Error.WriteLine(msg); } catch { }
            try { Log.Error("{Msg}", msg); } catch { }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            var msg = e.Exception?.ToString() ?? "Unobserved task exception";
            try { Console.Error.WriteLine(msg); } catch { }
            try { Log.Error(e.Exception, "Unobserved task exception"); } catch { }
        };

        try
        {
            if (!await StartServerAsync())
            {
                Environment.ExitCode = 1;
                return;
            }

            WebApplication? app;
            lock (Gate)
                app = _app;

            if (app != null)
                await app.WaitForShutdownAsync();
        }
        finally
        {
            await StopServerAsync();
            ReleaseSingleInstance();
        }
    }
}
