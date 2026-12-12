// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (c) 2026 Andreas Rottmann
//
// Datei: Program.Hosting.cs
// Zweck: Enthält Hosting-, Konfigurations-, Middleware- und Tray-Logik des API-Servers.
// Projekt: Photobox CameraBridge ApiServer
//
// Aufgaben:
// - WebApplication erstellen und konfigurieren
// - Logging, Services und Swagger einrichten
// - Middleware und Utility-Endpunkte registrieren
// - Start/Stop/Restart bereitstellen
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Photobox.Bridge.Shared;
using Serilog;

namespace Photobox.Bridge.ApiServer;

public static partial class Program
{
    internal const string CorsPolicyName = "BridgeCors";

    private static async Task<bool> StartServerAsync()
    {
        lock (Gate)
        {
            if (_app != null)
                return true;
        }

        try
        {
            var app = BuildApp(_args);
            await app.StartAsync();

            lock (Gate)
                _app = app;

            try
            {
                Console.WriteLine("[ApiServer] Started.");
                try
                {
                    var s = app.Services.GetRequiredService<IOptions<BridgeSettings>>().Value;
                    var pn = s?.PipeName ?? "";

                    Console.WriteLine($"[ApiServer] PipeName=\"{pn}\" (len={pn.Length})");
                    Log.Information("PipeName=\"{PipeName}\" (len={Len})", pn, pn.Length);
                }
                catch { }
            }
            catch { }
            try
            {
                Log.Information("ApiServer started.");
            }
            catch { }
            return true;
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine(ex); } catch { }

            try
            {
                Log.Error(ex, "ApiServer start failed.");
            }
            catch { }
            lock (Gate)
                _app = null;
            return false;
        }
    }

    private static async Task StopServerAsync()
    {
        WebApplication? app;
        lock (Gate)
        {
            app = _app;
            _app = null;
        }

        if (app == null)
            return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(cts.Token);
        }
        catch { }

        try
        {
            await app.DisposeAsync();
        }
        catch { }
        try
        {
            Log.CloseAndFlush();
        }
        catch { }
    }

    private static async Task RestartSelfProcessAsync()
    {
        try
        {
            Console.WriteLine("[ApiServer] Restart requested (process) ...");
        }
        catch { }
        try
        {
            Log.Information("ApiServer restart requested (process).");
        }
        catch { }

        try
        {
            await StopServerAsync();
        }
        catch { }
        try
        {
            await Task.Delay(150);
        }
        catch { }

        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException("The current executable path is unavailable.");
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var a in _args)
            psi.ArgumentList.Add(a);

        try
        {
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine(ex); } catch { }

            try
            {
                Log.Error(ex, "ApiServer restart failed.");
            }
            catch { }
            return;
        }

        await ExitProcessAsync("self_restart", 0);
    }

    private static WebApplication BuildApp(string[] args)
    {
        var builder = CreateBuilder(args);
        ConfigureAppConfiguration(builder, args);
        ConfigureLogging(builder);
        ConfigureServices(builder);

        var app = builder.Build();
        TryTriggerWorkerAutostart(app);

        var settings = app.Services.GetRequiredService<IOptions<BridgeSettings>>().Value;
        var startedUtc = DateTime.UtcNow;

        ConfigureBindings(app, settings);
        ConfigureMiddleware(app, settings);
        ConfigureSwagger(app);
        MapUtilityEndpoints(app);
        app.MapBridgeApiEndpoints(settings, startedUtc);

        return app;
    }

    private static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var options = new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        };

        return WebApplication.CreateBuilder(options);
    }

    private static void ConfigureAppConfiguration(WebApplicationBuilder builder, string[] args)
    {
        builder.Configuration.Sources.Clear();
        builder
            .Configuration.SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("ApiServer_settings.json", optional: false, reloadOnChange: true)
            .AddEnvironmentVariables(prefix: "PB_")
            .AddCommandLine(args);
    }

    private static void ConfigureLogging(WebApplicationBuilder builder)
    {
        var logFile =
            builder.Configuration.GetSection("Logging").GetValue<string>("LogFile")
            ?? "ApiServer_log.txt";
        var logPath = Path.Combine(AppContext.BaseDirectory, logFile);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true
            )
            .CreateLogger();

        builder.Host.UseSerilog();
    }

    private static void ConfigureServices(WebApplicationBuilder builder)
    {
        builder.Services.Configure<BridgeSettings>(builder.Configuration.GetSection("Bridge"));
        builder.Services.PostConfigure<BridgeSettings>(s =>
        {
            s.PipeName = NormalizePipeName(s.PipeName) ?? PipeNames.CommandPipe;
        });
        builder.Services.Configure<WorkerSettings>(builder.Configuration.GetSection("Worker"));
        builder.Services.Configure<HealthSettings>(builder.Configuration.GetSection("Health"));

        builder.Services.AddSingleton<BridgePipeClient>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<BridgeSettings>>();
            var s = opts.Value;
            Log.Information("BridgePipeClient using PipeName={PipeName}", s.PipeName);
            return new BridgePipeClient(opts);
        });

        // Eigener Pipe-Kanal nur für den Health-Ping (siehe WorkerHealthMonitor/HealthPipeClient):
        // eigene Verbindung + eigenes Gate, damit Capture/Refresh/Longpoll auf dem
        // Kommando-Singleton oben den Health-Ping nicht mehr serialisieren (FIX_PLAN.md Fix 2).
        builder.Services.AddSingleton<HealthPipeClient>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<BridgeSettings>>();
            return new HealthPipeClient(opts);
        });

        builder.Services.AddSingleton<StreamState>();
        builder.Services.AddSingleton<WorkerHealthState>();
        builder.Services.AddSingleton<WorkerProcessManager>();
        builder.Services.AddSingleton<WorkerHealthMonitor>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerHealthMonitor>());

        var rawSettings = builder.Configuration.GetSection("Bridge").Get<BridgeSettings>() ?? new BridgeSettings();
        var allowedOrigins = rawSettings.AllowedOrigins is { Length: > 0 }
            ? rawSettings.AllowedOrigins
            : null;

        builder.Services.AddCors(o =>
        {
            o.AddPolicy(CorsPolicyName, BuildCorsPolicy(allowedOrigins));
            o.AddDefaultPolicy(BuildCorsPolicy(allowedOrigins));
        });

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
    }

    private static void TryTriggerWorkerAutostart(WebApplication app)
    {
        try
        {
            var wset = app.Services.GetRequiredService<IOptions<WorkerSettings>>().Value;
            if (wset.AutoStartOnBoot)
            {
                var pm      = app.Services.GetRequiredService<WorkerProcessManager>();
                var monitor = app.Services.GetRequiredService<WorkerHealthMonitor>();
                _ = pm.EnsureStartedAsync("boot", CancellationToken.None);
                // Grace-Period setzen, damit der Monitor die Worker-Startphase nicht als
                // "connection LOST" wertet.
                monitor.NotifyWorkerStarted();
                Log.Information("Worker autostart on boot triggered (AutoStartOnBoot=true).");
            }
            else
            {
                Log.Information("Worker autostart on boot disabled (AutoStartOnBoot=false).");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Worker autostart on boot failed (ignored).");
        }
    }

    private static void ConfigureBindings(WebApplication app, BridgeSettings settings)
    {
        app.Urls.Clear();
        app.Urls.Add($"http://{settings.BindAddress}:{settings.Port}");
    }

    private static void ConfigureMiddleware(WebApplication app, BridgeSettings settings)
    {
        app.UseCors(CorsPolicyName);

        app.Use(async (ctx, next) =>
        {
            if (
                HttpMethods.IsOptions(ctx.Request.Method)
                && IsCorsPreflightRequest(ctx.Request)
            )
            {
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            await next();
        });

        app.UseStaticFiles(
            new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(
                    Path.Combine(AppContext.BaseDirectory, "wwwroot")
                ),
                RequestPath = "",
            }
        );

        app.Use(async (ctx, next) =>
        {
            if (string.IsNullOrWhiteSpace(settings.AuthKey))
            {
                await next();
                return;
            }

            if (BridgeApiEndpointMappings.IsPublic(ctx, settings.MjpegPath))
            {
                await next();
                return;
            }

            var key = BridgeApiEndpointMappings.GetKey(ctx);
            if (!string.Equals(key, settings.AuthKey, StringComparison.Ordinal))
            {
                ctx.Response.StatusCode = 401;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync("{\"error\":\"unauthorized\"}");
                return;
            }

            await next();
        });

        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (BridgePipeException ex)
            {
                if (ctx.Response.HasStarted)
                    throw;

                Log.Warning(
                    ex,
                    "BridgePipeException. code={Code} command={Command}",
                    ex.Code,
                    ex.Command
                );

                await BridgeApiEndpointMappings.MapBridgePipeError(ex).ExecuteAsync(ctx);
            }
            catch (BridgeException be)
            {
                if (ctx.Response.HasStarted)
                    throw;

                Log.Warning(be, "BridgeException. code={Code}", be.Code);
                await BridgeApiEndpointMappings.MapBridgeError(be).ExecuteAsync(ctx);
            }
        });
    }

    private static void ConfigureSwagger(WebApplication app)
    {
        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/swagger/v1/swagger.json", "Photobox Bridge API v1");
            options.RoutePrefix = "docs";
            options.DocumentTitle = "Photobox Bridge API";
            options.DisplayRequestDuration();
        });
    }

    private static void MapUtilityEndpoints(WebApplication app)
    {
        app.MapMethods(
                "/{*path}",
                [HttpMethods.Options],
                () => Results.NoContent()
            )
            .RequireCors(CorsPolicyName);

        app.MapGet("/swagger", () => Results.Redirect("/docs", permanent: false));
        app.MapGet("/swagger/index.html", () => Results.Redirect("/docs/index.html", permanent: false));
        app.MapGet("/openapi/v1.json", () => Results.Redirect("/swagger/v1/swagger.json", permanent: false));
    }

    private static Action<CorsPolicyBuilder> BuildCorsPolicy(string[]? allowedOrigins)
    {
        return policy =>
        {
            if (allowedOrigins is { Length: > 0 })
                policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod();
            else
                policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
        };
    }

    private static bool IsCorsPreflightRequest(HttpRequest request)
    {
        return request.Headers.ContainsKey("Origin")
            && request.Headers.ContainsKey("Access-Control-Request-Method");
    }
}
