// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (c) 2026 Andreas Rottmann
//
// Portable single-instance and replacement support.
using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace Photobox.Bridge.ApiServer;

public static partial class Program
{
    private static bool TryCreateOrOpenMutex(string name, out Mutex? mutex)
    {
        mutex = null;
        try
        {
            mutex = new Mutex(false, name, out _);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                mutex = Mutex.OpenExisting(name);
                return true;
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryCreateOrOpenEvent(string name, out EventWaitHandle? ev)
    {
        ev = null;
        try
        {
            ev = new EventWaitHandle(false, EventResetMode.AutoReset, name, out _);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                ev = EventWaitHandle.OpenExisting(name);
                return true;
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool SetupNamedObjects(out Mutex? mutex, out EventWaitHandle? ev)
    {
        mutex = null;
        ev = null;
        if (!OperatingSystem.IsWindows())
            return false;

        Mutex? createdMutex = null;
        EventWaitHandle? createdEvent = null;

        if (TryCreateOrOpenMutex(OneInstanceMutexName, out createdMutex)
            && TryCreateOrOpenEvent(ReplaceEventName, out createdEvent))
        {
            mutex = createdMutex;
            ev = createdEvent;
            _mutexNameUsed = OneInstanceMutexName;
            _eventNameUsed = ReplaceEventName;
            return true;
        }

        try { createdMutex?.Dispose(); } catch { }
        try { createdEvent?.Dispose(); } catch { }
        return false;
    }

    private static void InitializeSingleInstanceOrReplace(string[] args)
    {
        var enabled =
            GetBoolArg(args, "--one-instance")
            ?? GetBoolArg(args, "--one_instance")
            ?? GetBoolArg(args, "--on-instance")
            ?? true;

        if (!enabled)
        {
            try { Console.WriteLine("[ApiServer] one-instance disabled via flag."); } catch { }
            return;
        }

        if (!SetupNamedObjects(out _oneInstanceMutex, out _replaceEvent))
        {
            try { Console.WriteLine("[ApiServer] one-instance setup failed; continuing without replace mode."); } catch { }
            try { Log.Warning("one-instance setup failed; continuing without replace mode."); } catch { }
            return;
        }

        try
        {
            _ownsMutex = _oneInstanceMutex!.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }
        catch
        {
            _ownsMutex = false;
        }

        try
        {
            Console.WriteLine(
                $"[ApiServer] one-instance enabled. ownsMutex={_ownsMutex} mutex={_mutexNameUsed} event={_eventNameUsed}"
            );
        }
        catch { }

        if (_ownsMutex)
        {
            StartReplaceListener();
            return;
        }

        try { Console.WriteLine("[ApiServer] Existing instance found. Requesting replace ..."); } catch { }
        try { _replaceEvent?.Set(); } catch { }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(15))
        {
            try
            {
                if (_oneInstanceMutex!.WaitOne(500))
                {
                    _ownsMutex = true;
                    break;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
                break;
            }
            catch { }
        }

        if (!_ownsMutex)
        {
            try { Console.Error.WriteLine("[ApiServer] Replace timed out. Could not acquire one-instance mutex."); } catch { }
            Environment.Exit(2);
            return;
        }

        try { Console.WriteLine("[ApiServer] Replace successful. Starting new instance."); } catch { }
        StartReplaceListener();
    }

    private static void StartReplaceListener()
    {
        if (_replaceEvent == null)
            return;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    _replaceEvent.WaitOne();
                    await ExitProcessAsync("replaced_by_new_instance", 0);
                    break;
                }
                catch
                {
                    try { await Task.Delay(250); } catch { }
                }
            }
        });
    }

    private static async Task ExitProcessAsync(string reason, int exitCode)
    {
        if (Interlocked.Exchange(ref _exitInProgress, 1) == 1)
            return;

        try
        {
            try { Console.WriteLine($"[ApiServer] Exiting. Reason={reason}"); } catch { }
            try { Log.Information("ApiServer exiting. Reason={Reason}", reason); } catch { }
            await StopServerAsync();
            ReleaseSingleInstance();
        }
        finally
        {
            Environment.Exit(exitCode);
        }
    }

    private static void ReleaseSingleInstance()
    {
        try
        {
            if (_ownsMutex && _oneInstanceMutex != null)
            {
                _oneInstanceMutex.ReleaseMutex();
                _ownsMutex = false;
            }
        }
        catch { }

        try { _oneInstanceMutex?.Dispose(); } catch { }
        try { _replaceEvent?.Dispose(); } catch { }
        _oneInstanceMutex = null;
        _replaceEvent = null;
    }

    private static bool? GetBoolArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                continue;

            if (i + 1 >= args.Length)
                return true;

            var v = (args[i + 1] ?? "").Trim();
            if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1")
                return true;
            if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0")
                return false;
            if (v.StartsWith("-", StringComparison.Ordinal))
                return true;
            return null;
        }

        return null;
    }

    private static string? NormalizePipeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        name = name.Trim();
        const string legacyWindowsPrefix = @"\\.\pipe\";
        if (name.StartsWith(legacyWindowsPrefix, StringComparison.OrdinalIgnoreCase))
            name = name.Substring(legacyWindowsPrefix.Length);

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
