# CameraBridgeCli

Minimales Kommandozeilen-Tool, das den **Photobox CameraBridge ApiServer** per HTTP fernsteuert.
Gedacht für Skripte, Automatisierung und Tests, ohne selbst Browser/Postman/curl bedienen zu müssen.

> Dieses Repo enthält **nur** das CLI. Der ApiServer (`Photobox.Bridge.ApiServer` /
> `Photobox.Bridge.Shared` / `Photobox.Bridge.WorkerIpc`) liegt in einem eigenen Projekt und
> wird von diesem Tool nicht verändert — siehe [AGENTS.md](AGENTS.md).

## Voraussetzungen

- .NET 8 Runtime (Ziel: `net8.0`, konsolenbasiert, plattformunabhängig lauffähig; Build als
  `win-x64` Single-File-Exe für den Zielrechner)
- Ein laufender CameraBridge ApiServer, erreichbar per HTTP (Standard: `http://127.0.0.1:8052`)

## Build

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Ergebnis: `CameraBridgeCli.exe`

## Verwendung

```text
CameraBridgeCli.exe capture --filename "C:\photos\test.jpg"
CameraBridgeCli.exe liveview start
CameraBridgeCli.exe liveview stop
CameraBridgeCli.exe status
CameraBridgeCli.exe cameras
CameraBridgeCli.exe settings --iso 400
CameraBridgeCli.exe restart
```

Jeder Befehl entspricht einem einzelnen HTTP-Call an den ApiServer und gibt dessen Antwort als
JSON auf stdout aus (Details und die genaue Endpunkt-Zuordnung in [spec.md](spec.md)).

## Verbindung konfigurieren

| Option | Env-Var | Default | Bedeutung |
|---|---|---|---|
| `--url <url>` | `CAMERABRIDGE_URL` | `http://127.0.0.1:8052` | Basis-URL des ApiServers |
| `--api-key <key>` | `CAMERABRIDGE_API_KEY` | _(leer)_ | Wird als `X-Api-Key`-Header gesendet, falls der ApiServer `AuthKey` konfiguriert hat |

Beispiel:

```powershell
CameraBridgeCli.exe --url http://127.0.0.1:8052 --api-key secret123 status
```

## Exit Codes

| Code | Bedeutung |
|---|---|
| 0 | Erfolg |
| 1 | Fehler vom ApiServer (z. B. `capture_failed`, `no_camera`, `device_busy`) |
| 2 | Ungültige Kommandozeilen-Argumente |
| 3 | ApiServer nicht erreichbar (Verbindungsfehler/Timeout) |
| 4 | Nicht autorisiert (401, falscher/fehlender API-Key) |

## Lizenz

AGPL-3.0-or-later, analog zum ApiServer-Projekt.
