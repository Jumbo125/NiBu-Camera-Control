# CameraBridgeCli

Minimales Kommandozeilen-Tool, das den **Photobox CameraBridge ApiServer** per HTTP fernsteuert.
Gedacht für Skripte, Automatisierung und Tests, ohne selbst Browser/Postman/curl bedienen zu müssen.

> Dieses Repo enthält **nur** das CLI. Der ApiServer (`Photobox.Bridge.ApiServer` /
> `Photobox.Bridge.Shared` / `Photobox.Bridge.WorkerIpc`) liegt in einem eigenen Projekt und
> wird von diesem Tool nicht verändert — siehe [AGENTS.md](AGENTS.md).

## Voraussetzungen

- .NET 8 SDK nur zum Bauen. Die Publish-Skripte erzeugen eigenständige Linux-Binaries; auf dem
  Zielsystem ist keine .NET-Runtime nötig.
- Ein laufender CameraBridge ApiServer, erreichbar per HTTP (Standard: `http://127.0.0.1:8052`)

## Build

```bash
chmod +x build_arm.sh build_amd.sh
./build_arm.sh # Raspberry Pi mit 64-Bit-OS (linux-arm64)
./build_amd.sh # Ubuntu-PC/Server mit AMD64 bzw. Intel 64 Bit (linux-x64)
```

Die Ergebnisse liegen in `artifacts/linux-arm64/` bzw. `artifacts/linux-x64/` und heißen
jeweils `CameraBridgeCli`.

Die Skripte laufen direkt unter Linux und auch unter WSL (Ubuntu). Cross-Publishing von einem
AMD64-WSL-System für ARM64 funktioniert; ein Raspberry Pi ist zum Erstellen der Datei nicht
erforderlich. Beim ersten Publish benötigt WSL Internetzugriff, damit das .NET-SDK das passende
Linux-Runtime-Pack laden kann.

> `build_arm.sh` zielt auf 64-Bit-Raspberry-Pi-OS (`linux-arm64`). Ein altes 32-Bit-System
> benötigt stattdessen einen Publish für `linux-arm`.

## Verwendung

```text
./CameraBridgeCli capture --filename "/photos/test.jpg"
./CameraBridgeCli liveview start
./CameraBridgeCli liveview stop
./CameraBridgeCli status
./CameraBridgeCli cameras
./CameraBridgeCli settings --iso 400
./CameraBridgeCli restart
./CameraBridgeCli worker_status
./CameraBridgeCli worker_restart
./CameraBridgeCli worker_show_devices
./CameraBridgeCli worker_select_device_serial "ABC123"
./CameraBridgeCli worker_select_device_id 0
```

Jeder Befehl entspricht einem einzelnen HTTP-Call an den ApiServer und gibt dessen Antwort als
JSON auf stdout aus (Details und die genaue Endpunkt-Zuordnung in [spec.md](spec.md)).

Die Worker-Befehle können alternativ mit Bindestrichen geschrieben werden, beispielsweise
`worker-select-device-serial`. Ihre Ausgabe ist JSON und deshalb direkt mit `json_decode()`
in PHP bzw. `json.loads()` in Python auswertbar. Für die Geräteauswahl ist die Seriennummer
der ID vorzuziehen, da sich IDs nach einem erneuten Erkennen der Geräte ändern können.

Auch Fehler werden als JSON auf `stderr` ausgegeben, zum Beispiel
`{ "ok": false, "error": { "code": "api_error", "message": "..." } }`. Der Exit-Code
bleibt die verlässliche Unterscheidung zwischen Erfolg (`0`) und Fehler.

## Verbindung konfigurieren

| Option | Env-Var | Default | Bedeutung |
|---|---|---|---|
| `--url <url>` | `CAMERABRIDGE_URL` | `http://127.0.0.1:8052` | Basis-URL des ApiServers |
| `--api-key <key>` | `CAMERABRIDGE_API_KEY` | _(leer)_ | Wird als `X-Api-Key`-Header gesendet, falls der ApiServer `AuthKey` konfiguriert hat |

Beispiel:

```bash
./CameraBridgeCli --url http://camera-server:8052 --api-key secret123 status
```

Bei `capture --mode file` bezeichnet `--filename` einen Pfad auf dem Rechner, auf dem der
ApiServer läuft. Steht der ApiServer auf Windows und das CLI auf Linux oder Raspberry Pi, muss
also weiterhin ein Windows-Pfad wie `C:\\photos\\test.jpg` übergeben werden. Das CLI kann den
Dateiexistenzstatus dieses entfernten Pfads nicht prüfen; zum Überschreiben deshalb explizit
`--overwrite` verwenden. Bei `capture --mode jpeg` ist `--filename` dagegen der lokale
Ausgabepfad des Linux-Clients.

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
