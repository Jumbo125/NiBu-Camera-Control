# NiBuLauncher (WinForms, .NET 8)

Dieses Projekt ist ein WinForms-Launcher (GUI + Tray) für die NiBu Photobooth-Scripts unter `./launcher/`.

## Was die GUI kann
- Startet standardmäßig mit Admin-Rechten (UAC), damit BAT-Scripts Output in der Logbox angezeigt werden kann.

- Buttons: Install/Uninstall/Firewall/Unblock/TaskScheduler/Start/Stop/Logs + "Alles ausführen".
- Tray-Icon (Doppelklick öffnet GUI).
- Statusanzeige: Caddy, Bridge API, Python, Py-Rescue (Process + Healthcheck).
- Konsolenfenster (Logbox) zeigt StdOut/StdErr der Scripts.

## Ports / Healthchecks
Kein PHP mehr (kein `php/`-Ordner, kein `php-cgi.exe`, kein Port 8051,
kein `caddy_php_port.json`).

- Caddy-Port aus `launcher/caddy_port.json` (Key `CADDY_PORT`), normalerweise `8050`; fehlt die Datei, Fallback `8050`.
- Bridge-Port aus `booth/tools/camerabridge/APIServer/ApiServer_settings.json` (Key `Bridge.Port` oder `Port`), normalerweise `8052`.
- Python-Port (`Python_ServerPort`) und Watchdog/Rescue-Port (`WatchdogPort`) aus
  `booth/tools/python_portable/server_config.json`, normalerweise `8053` bzw. `8054`.
  `AuthKey` wird nur auf Vorhandensein geprüft, nie geloggt oder angezeigt.

Healthchecks nach dem Start:
- Caddy: `GET http://127.0.0.1:8050/watchdog/_health.txt`
- Python-Hauptserver über Caddy: `GET http://127.0.0.1:8050/pyapi/ping` → `{"ok": true}`
- Python-Rescue-Server direkt: `GET http://127.0.0.1:8054/ping` → `{"ok": true}`

`PreflightChecker` prüft vor jedem Start zusätzlich, ob `caddy_windows_amd64.exe`,
`Caddy\Caddyfile`, `python.exe`, `python_server.py`, `watchdog_server.py` und
`server_config.json` vorhanden sind und `server_config.json` plausibel ist.

## Build
Voraussetzung: .NET SDK 8.x, Visual Studio 2022 oder `dotnet` CLI.

```powershell
cd .\src\NiBuLauncher

dotnet build -c Release
```

## Portable EXE (Single-File)
```powershell
cd .\src\NiBuLauncher

# x64
dotnet publish -c Release -r win-x64 --self-contained true ^
  /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true

# x86
dotnet publish -c Release -r win-x86 --self-contained true ^
  /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true
```

> Hinweis zur Windows-7-Anforderung: Microsoft listet Windows 7 **nicht** als unterstütztes OS für .NET 8.
> Wenn Win7 wirklich zwingend ist, braucht es einen **separaten Build** (z.B. .NET 6 oder .NET Framework 4.8).

## Icon
Das Icon liegt in `src/NiBuLauncher/Assets/nibu.ico` und wird via `<ApplicationIcon>` in die EXE eingebettet.
GUI + Tray verwenden das Icon aus der EXE (`Icon.ExtractAssociatedIcon`).
