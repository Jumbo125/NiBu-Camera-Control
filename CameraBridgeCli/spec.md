# spec.md — CameraBridgeCli

Technische Spezifikation. Quelle für die HTTP-Details ist der ApiServer-Code unter
`...\DEV\APIServer\Photobox.Bridge.ApiServer\Api\BridgeApiEndpointMappings.cs` (nur lesend
referenziert, siehe [AGENTS.md](AGENTS.md)).

## 1. Architektur

```
CameraBridgeCli      --HTTP-->  Photobox.Bridge.ApiServer  --Named Pipe-->  Worker  -->  Kamera
                      (Standard: http://127.0.0.1:8052)
```

Das CLI enthält keine eigene Geschäftslogik. Jeder Befehl ist ein einzelner HTTP-Request;
die Antwort des ApiServers wird (ggf. leicht formatiert) ausgegeben.

## 2. Verbindung

| Quelle | Beschreibung |
|---|---|
| `--url <url>` / `CAMERABRIDGE_URL` | Basis-URL, Default `http://127.0.0.1:8052` |
| `--api-key <key>` / `CAMERABRIDGE_API_KEY` | wird als Header `X-Api-Key: <key>` gesendet |

Der ApiServer prüft den Key nur, wenn er selbst eine `AuthKey` konfiguriert hat
(`BridgeSettings.AuthKey`, siehe `BridgeSettings.cs`); `GET /api/status` und der MJPEG-Pfad
sind davon unabhängig immer öffentlich (`BridgeApiEndpointMappings.IsPublic`).

## 3. Befehle → Endpunkte

### `capture --filename <path> [--overwrite] [--mode file|jpeg] [--iso <v>] [--shutter <v>] [--white-balance <v>] [--aperture <v>] [--exposure <v>] [--liveview-after]`

- `POST /api/capture`
- Body (`CaptureApiRequestDto`):

  ```json
  {
    "mode": "file",
    "path": "C:\\photos\\test.jpg",
    "overwrite": true,
    "iso": null,
    "shutter": null,
    "whiteBalance": null,
    "aperture": null,
    "exposure": null,
    "startLiveViewAfterCapture": false
  }
  ```

- `--filename` wird auf das Feld `path` gemappt (vollständiger Zielpfad). Bei `mode=file`
  gehört der Pfad zum ApiServer-Rechner. Ein CLI auf einem anderen System kann dessen
  Dateistatus nicht prüfen; zum Überschreiben ist deshalb explizit `--overwrite` anzugeben.
  Bei `mode=jpeg` ist `--filename` ein lokaler Ausgabe-Pfad des CLI. Existiert diese Datei
  bereits, setzt das CLI `overwrite` automatisch auf `true`.
- Antwort (`mode=file`): `CaptureFileResultDto` → `{ "ok": true, "file": "C:\\photos\\test.jpg" }`
- Antwort (`mode=jpeg`): rohe `image/jpeg`-Bytes (kein JSON) — für die CLI nur relevant, falls
  `--mode jpeg` zusammen mit `--filename` als Ausgabe-Pfad zum lokalen Abspeichern genutzt wird.
- **Offene Design-Frage:** Die exakte Rolle von `fileName` vs. `path` in
  `CaptureRequestDto` (Shared) ist im ApiServer-Code nicht eindeutig dokumentiert
  (`fileName`: "Optional. If overwrite=true, should be set."). Vor Implementierung mit einem
  echten ApiServer-Aufruf verifizieren, ob `path` den vollen Pfad inkl. Dateiname erwartet oder
  nur ein Verzeichnis.

### `liveview start`

- `POST /api/liveview/start`, kein Body.
- Antwort: Text `ok`.

### `liveview stop`

- `POST /api/liveview/stop`, kein Body.
- Antwort: Text `ok`.

### `status`

- `GET /api/status`
- Antwort (Auszug, `StatusDto` + Zusatzfelder): `httpRunning`, `liveViewRunning`, `selected`,
  `manufacturer`, `model`, `serial`, `streamRunning`, `streamClients`, `framesActive`,
  `framesTotal`, `recoveryState`, `cameraResponsive`, `workerReachable`, `workerLastError`, …
- Kein Auth-Key nötig (immer öffentlich).

### `cameras`

- `GET /api/cameras`
- Antwort: `CameraInfoDto[]` → `[{ "id": 0, "displayName": "...", "manufacturer": "...", "model": "...", "serial": "...", "port": "...", "isConnected": true }]`

### `settings --iso <v> [--shutter <v>] [--white-balance <v>]`

- Ohne Flags: `GET /api/settings` → `CameraSettingsDto`
  (`iso`, `shutter`, `whiteBalance`, `isoOptions[]`, `shutterOptions[]`, `whiteBalanceOptions[]`).
- Mit mindestens einem Flag: `POST /api/settings`, Body (`CameraSettingsUpdateRequestDto`):

  ```json
  { "iso": "400", "shutter": null, "whiteBalance": null }
  ```

  Antwort: Text `ok`.

### `restart`

- `POST /api/worker/restart`, kein Body.
- Startet **nicht** den ApiServer-Prozess selbst, sondern nur den Kamera-Worker-Prozess neu
  (`WorkerProcessManager.EnsureStartedAsync`). Entspricht dem Tray-Menüpunkt "Restart Worker",
  nicht "Restart ApiServer".
- Antwort: JSON-Objekt mit `ok`/`error` (Form abhängig von `WorkerProcessManager`-Rückgabewert).

### Worker- und Gerätebefehle

Die folgenden Befehle akzeptieren ebenso die Schreibweise mit Bindestrichen anstelle von
Unterstrichen. Ihre erfolgreiche stdout-Ausgabe ist immer JSON und damit direkt aus PHP oder
Python parsebar.

| CLI-Befehl | HTTP-Request | JSON-Ausgabe / Bedeutung |
|---|---|---|
| `worker_status` | `GET /api/worker/ping` | `{ "ok": true, "ms": 12 }`; echter Named-Pipe-Ping zum Worker |
| `worker_start` | `POST /api/worker/restart` | `{ "ok": true, "error": null }`; startet Worker.exe |
| `worker_restart` | `POST /api/worker/restart` | wie `worker_start`; Single-Instance-Worker ersetzt die alte Instanz |
| `worker_show_devices` | `GET /api/cameras` | Array der verfügbaren `CameraInfoDto`-Objekte |
| `worker_select_device_id <id>` | `POST /api/select?id=<id>` | `{ "ok": true, "selectedBy": "id", "value": 0 }` |
| `worker_select_device_serial <serial>` | `POST /api/select?serial=<serial>` | `{ "ok": true, "selectedBy": "serial", "value": "ABC123" }` |

Die Geräteauswahl wird vom ApiServer zum Worker weitergereicht. Der Worker muss deshalb
erreichbar sein; er wird bei `worker_start`/`worker_restart` durch den ApiServer gestartet.
Für eine stabile Zuordnung sollte `worker_select_device_serial` bevorzugt werden.

## 4. Nicht im Scope (v1)

Bewusst nicht als eigene CLI-Befehle abgebildet, obwohl der ApiServer sie anbietet:
`/api/refresh`, `/api/liveview/fps`, `/api/watchdog`,
`/api/camera/recovery/reset`, `/api/worker/reachable`,
`/api/capture-liveview`, MJPEG-Stream-Anzeige. Können bei Bedarf später nach demselben Muster
(Tabelle oben erweitern → implementieren) ergänzt werden.

## 5. Fehlerbehandlung

ApiServer liefert Fehler als RFC7807 Problem Details (`Results.Problem(...)`) mit Feldern
`type` (= stabiler `code`, z. B. `no_camera`, `device_busy`, `capture_failed`, `timeout`) und
passendem HTTP-Status (404/409/422/504/500). Das CLI:

- gibt den `detail`/`type` auf stderr aus,
- beendet sich mit Exit Code 1 bei jedem ApiServer-Fehler (4xx/5xx außer 401),
- Exit Code 4 speziell bei 401 (Auth-Key falsch/fehlend),
- Exit Code 3, wenn der HTTP-Request selbst fehlschlägt (Verbindung/Timeout, ApiServer nicht
  erreichbar),
- Exit Code 2 bei ungültigen/fehlenden CLI-Argumenten (z. B. `capture` ohne `--filename`).

## 6. Ausgabeformat

JSON-Antworten werden unverändert (ggf. eingerückt) auf stdout ausgegeben. Text-Antworten
(`ok`) werden 1:1 durchgereicht. Keine zusätzliche Interpretation/Umformatierung der Felder,
damit die CLI-Ausgabe 1:1 mit der dokumentierten ApiServer-API übereinstimmt.

Die Worker- und Gerätebefehle geben bei Erfolg ausschließlich JSON auf stdout aus. Fehler
werden als JSON auf stderr ausgegeben und haben stets dieses Schema:

```json
{ "ok": false, "error": { "code": "invalid_args", "message": "..." } }
```

Der Exit-Code bleibt maßgeblich: `0` ist Erfolg, jeder andere Code ist ein Fehler gemäß
Abschnitt 5. Beim `worker_status` ist zusätzlich das JSON-Feld `ok` zu prüfen, weil ein
nicht erreichbarer Worker als reguläre API-Antwort `{ "ok": false, ... }` zurückkommt.
