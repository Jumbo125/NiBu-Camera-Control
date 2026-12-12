# plan.md — Implementierungsplan `WorkerLinux` (libgphoto2-Worker)

Dieser Plan enthält alles, was zur Implementierung gebraucht wird, ohne den
Windows-Worker (`Worker/Photobox.CameraBridge`) erneut analysieren zu müssen.
Quelle der hier zusammengefassten Fakten: vollständige Lektüre von
`Worker/Photobox.CameraBridge/Core/*.cs`, `Worker/Photobox.CameraBridge/Ipc/*.cs`,
`Worker/Photobox.Bridge.Shared/*.cs`, `Worker/Photobox.Bridge.WorkerIpc/*.cs`,
`CAMERA_RECOVERY_CIRCUIT_BREAKER.md` (DEV-Root) und `Worker/Convert_toLinux_Worker.md`.

## 0. Grundentscheidung

**Eigenständiges neues Projekt**, kein Umbau/Multi-Targeting des bestehenden
`Photobox.CameraBridge` (WinForms, net48, x86, Canon EDSDK + Nikon
`CameraControl.Devices` + WIA/`PortableDeviceLib`). Begründung:

- Diese SDKs sind reiner Windows-Code (P/Invoke auf Windows-DLLs, COM, WMI,
  `cfgmgr32`, WinForms-Message-Pump für SDK-Callbacks) — nicht nach Linux
  portierbar.
- Null Risiko für den produktiven Windows-Worker, wenn er unverändert bleibt.
- Folgt dem bereits etablierten Muster `CameraBridgeCli` (eigenständiges
  Projekt statt Umbau).
- Keine gepflegte .NET-Bindung für libgphoto2 verfügbar (recherchiert:
  `libgphoto2` / `gphoto2_cl_binding` NuGet-Pakete, `libgphoto2-sharp` —
  letzte Updates aller Optionen ca. 2018). Daher: `gphoto2`-CLI über
  `ProcessStartInfo` + `ArgumentList`, wie von der Spec als Fallback
  vorgesehen.

**Ordner:** `WorkerLinux/` (DEV-Root, Geschwister von `Worker/`, `APIServer/`,
`CameraBridgeCli/`).

**Nicht anfassen — auch nicht additiv:** `Worker/Photobox.CameraBridge/*`,
`Worker/CameraControl.Devices/*`, `Worker/Canon.Eos.Framework/*`,
`Worker/PortableDeviceLib/*`, `Worker/Photobox.Bridge.WorkerIpc/*`.

**Keine Änderung an Bestandscode nötig.** `APIServer` und `Worker` laufen
immer als Paar auf demselben Betriebssystem (Windows-Paar:
`APIServer` + `Worker/Photobox.CameraBridge`; Linux-Paar: `APIServer` +
`WorkerLinux`) — es gibt also keinen Laufzeit-Grund, die bestehende
`Worker/Photobox.Bridge.WorkerIpc.csproj` (aktuell nur `net48`) um ein
`net8.0`-Target zu erweitern. Stattdessen bekommt `WorkerLinux` eine **eigene,
net8.0-native Kopie** der drei winzigen, plattformneutralen Dateien
`BridgeIpcServer.cs`, `IBridgeWorker.cs`, `IpcJson.cs` (reiner Code auf
`System.IO.Pipes`/`DataContractJsonSerializer`-Basis, 1:1 fachlich identisch,
nur als eigenständige Quelle gepflegt). Einzige echte Abhängigkeit auf
Bestandscode: `Worker/Photobox.Bridge.Shared` (`netstandard2.0` — DTOs,
`Commands`, `ErrorCodes`, `PipeRequest`/`PipeResponse`) wird unverändert per
`ProjectReference` eingebunden, NICHT kopiert — das ist der eine Teil, der
wortwörtlich identisch mit dem Windows-Worker bleiben muss, und ein Verweis
auf die Originalquelle garantiert das zuverlässiger als eine Hand-Kopie.

## 1. IPC-Vertrag (verbindlich, aus `Photobox.Bridge.Shared`)

### Commands (`Commands.cs`)
`status.get`, `cameras.list`, `camera.select`, `camera.refresh`,
`liveview.start`, `liveview.stop`, `liveview.fps.get`, `liveview.fps.set`,
`settings.get`, `settings.set`, `capture`, `watchdog.get`, `watchdog.set`,
`frame.wait_next`, `camera.recovery.reset`, `worker.shutdown`.

### Error Codes (`BridgeProtocol.cs`)
`unauthorized`, `no_camera`, `not_found`, `device_busy`, `cannot_focus`,
`timeout`, `capture_failed`, `refresh_timeout`, `refresh_failed`,
`invalid_request`, `internal_error`. Transport: `BridgeErrorException(code, message)`.

### Protokoll
Längenpräfixiertes (4-Byte little-endian Int32) UTF-8-JSON auf einer Named
Pipe. `PipeRequest{id,cmd,payload}` → `PipeResponse{id,ok,errorCode,
errorMessage,payload}. Pipe-Name im Linux-Release Default Photobox.CameraBridge.CommandPipe,
überschreibbar über appsettings.json
(`pipeName` / `ipc.pipeName` / Legacy `ipcPipeName`), Legacy-Präfix
`\\.\pipe\` muss akzeptiert und abgeschnitten werden (siehe
`NormalizePipeName` in `Worker/Photobox.CameraBridge/Program.cs`).

### `IBridgeWorker` (zu implementieren)
```csharp
Task<WorkerStatusDto> GetStatusAsync(CancellationToken ct);
Task<List<CameraInfoDto>> GetCamerasAsync(CancellationToken ct);
Task<bool> SelectCameraAsync(SelectRequestDto req, CancellationToken ct);
Task RefreshAsync(RefreshRequestDto req, CancellationToken ct);
Task StartLiveViewAsync(CancellationToken ct);
Task StopLiveViewAsync(CancellationToken ct);
Task<int> GetLiveViewFpsAsync(CancellationToken ct);
Task SetLiveViewFpsAsync(int fps, CancellationToken ct);
Task<CameraSettingsDto?> GetSettingsAsync(CancellationToken ct);
Task<bool> SetSettingsAsync(CameraSettingsDtoPartial patch, CancellationToken ct);
Task<CaptureFileResultDto> CaptureToFileAsync(CaptureRequestDto req, CancellationToken ct);
Task<byte[]> CaptureJpegAsync(CaptureRequestDto req, CancellationToken ct);
Task<WatchdogDto> GetWatchdogAsync(CancellationToken ct);
Task<WatchdogDto> SetWatchdogAsync(bool enabled, CancellationToken ct);
Task<OkDto> ResetCameraRecoveryAsync(CancellationToken ct);
Task<(long Seq, byte[]? Jpeg, string? LastFrameUtc)> WaitNextFrameAsync(long lastSeq, int timeoutMs, CancellationToken ct);
```

### DTOs (Feldnamen/JSON-Namen exakt aus `Dtos.cs`, NICHT ändern)
- `WorkerStatusDto`: liveViewRunning, selected, manufacturer, model, serial,
  framesTotal, frameAgeMs, lastFrameUtc, source{serial,id},
  watchdogEnabled, cameraResponsive (default true), lastSdkOkUtc,
  recoveryState ("normal"|"cooldown"|"locked_fault"), recoveryReason,
  recoveryCooldownUntilUtc.
- `CameraInfoDto`: id, displayName, manufacturer, model, serial, port, isConnected.
- `CameraSettingsDto`: iso, shutter, whiteBalance, aperture, exposure (double?)
  + isoOptions[], shutterOptions[], whiteBalanceOptions[], apertureOptions[],
  exposureOptions[] (alle `List<string>`).
- `CameraSettingsDtoPartial` (nur settings.set): iso, shutter, whiteBalance,
  aperture (alle optional string), exposure (optional double).
- `SelectRequestDto`: serial?, id?(int). `RefreshRequestDto`: timeoutMs (Default 4000).
- `CaptureRequestDto`: mode ("file"|"jpeg"), overwrite, fileName?, path?,
  applySettings, resetAfterShoot (Default true), iso?, shutter?,
  whiteBalance?, aperture?, exposure?(double).
- `CaptureFileResultDto`: ok, file. `CaptureJpegResultDto`: contentType,
  jpegBase64 (Base64-Encoding passiert in `BridgeIpcServer`, NICHT im Worker —
  `CaptureJpegAsync` liefert rohe `byte[]`).
- `FrameWaitRequestDto`: lastSeq, timeoutMs (Default 1500).
  `FrameWaitResponseDto`: seq, jpegBase64?, lastFrameUtc?.
- `WatchdogDto`: enabled. `OkDto`: ok.

## 2. Referenzverhalten des Windows-Worker (1:1 nachzubilden, gphoto2-seitig)

### `CameraHost.cs` (Referenz, NICHT portieren — Logik neu bauen)
Zwei Semaphoren: `_captureGate` (Capture exklusiv) und `_switchGate`
(serialisiert Select/Start/Stop). Wichtige Methoden und ihr Verhalten:
- `RefreshAsync()` — Geräte neu enumerieren.
- `GetCameraList()` → `List<CameraInfoDto>`.
- `SelectCamera(int id)` / `SelectCameraBySerial(string)` — stoppen LiveView
  und warten auf Capture-Gate vor dem Wechsel.
- `GetSettings()` → `CameraSettingsDto` mit Value + Options pro Feld.
- `SetSettingsAsync(iso,shutter,wb,aperture,exposure)` — stoppt LiveView
  temporär, retried bei "busy", startet LiveView danach neu.
- `CaptureAsync` / `CaptureWithTemporarySettingsAsync` — wendet Temp-Settings
  an, capturet, stellt bei `resetAfterShoot` die alten Settings wieder her,
  stoppt LiveView vor Capture und startet sie danach neu (sofern vorher an).
- `StartLiveView()` / `StopLiveView()`.
- `TryCloseSelectedCameraConnection()` — harte Verbindungstrennung.
- `TryHardRecoverAsync()` — LiveView stoppen, Verbindung schließen, Refresh
  (8s Timeout), Kamera 0 neu auswählen.
- Retry/Backoff: exponentiell, bis 8 Versuche, bei Exceptions deren Message
  "busy" enthält.

### `LiveViewPump.cs` (Referenz)
Poll-Loop, holt Frame, extrahiert JPEG über SOI-Marker `0xFFD8`, schreibt in
`FrameHub`. KeepAlive alle `max(15, KeepAliveSeconds)`s. Watchdog: kein Frame
>2s → `StopLiveView()`+`StartLiveView()`-Neustart. Nach 5 aufeinanderfolgenden
Fehlversuchen (Zähler wird NUR bei echtem Frame-Erfolg zurückgesetzt, NICHT
pro `Start()`-Aufruf) → `event Action Stuck`. `TargetFps`/`SetTargetFps`
(geklemmt 1–60), schläft die verbleibende Frame-Periode ab.

### `FrameHub.cs` (Referenz — 1:1 kopierbar, plattformneutral, keine Windows-Deps)
Single-Slot-JPEG-Puffer. `Update(jpeg)` speichert Bytes, erhöht `_seq`,
löst wartende `WaitNextAsync`-Aufrufer über eine `TaskCompletionSource` aus
und erzeugt sofort eine neue TCS. `WaitNextAsync(lastSeq, ct)` liefert sofort,
wenn `seq` sich bereits geändert hat, sonst wartet es auf die TCS.
`GetLatest()`, `TotalFrames`, `LastFrameTick` (Stopwatch).

### `UsbReconnectWatchdog.cs` (Referenz — Circuit Breaker)
800ms-Poll. States: `Normal`/`Cooldown`/`LockedFault`
(`SINGLE_RECOVERY`/`CONTROLLED_RETRY`/`ONE_WORKER_RESTART` sind transiente
Aktionen, keine persistenten States — siehe vollständiges Zustandsdiagramm in
`CAMERA_RECOVERY_CIRCUIT_BREAKER.md`, DEV-Root). Exaktes Sollverhalten
(verbindlich für die Neuimplementierung):

1. **NORMAL → SINGLE_RECOVERY**: Auslöser = `LiveViewPump.Stuck`, MTP-busy-
   artiger Fehler, oder wiederholt fehlende Frames bei erreichbarem Worker.
   Genau EIN Hard-Reconnect: LiveView stoppen → Verbindung schließen →
   (Windows: gezielter PnP-Zyklus; **Linux: kein Geräte-Reset im Prozess,
   nur Re-Enumeration über `gphoto2 --auto-detect`**) → Refresh (8s Timeout)
   → Kamera 0 auswählen → einmal die gewünschte Operation versuchen.
   **Erfolg** = tatsächlich empfangenes Frame ODER vollständiger Capture
   (reines "Kamera wieder in der Liste" zählt NICHT). Bei Erfolg: `TotalFrames`
   in `FrameHub` muss binnen 6s (`RealSuccessWaitTimeout`) steigen.
2. **SINGLE_RECOVERY → COOLDOWN** bei Fehlschlag: LiveView bleibt aus, kein
   weiterer Reset-Versuch, `status.get` bleibt sofort erreichbar
   (Snapshot-Cache, kein Zugriff auf den eigentlichen Kamera-Call-Pfad),
   Dauer mindestens 10 Minuten, `recoveryState="cooldown"` +
   `recoveryCooldownUntilUtc` im Status sichtbar.
3. **COOLDOWN → CONTROLLED_RETRY** nach Ablauf: genau ein weiterer
   Recovery-Versuch mit denselben Erfolgskriterien wie oben, global pro
   Kamera gesperrt (keine Parallel-Trigger durch HTTP-Poll o. ä.).
4. **CONTROLLED_RETRY → ONE_WORKER_RESTART** bei erneutem Fehlschlag: genau
   EIN Worker-Prozess-Neustart (`RequestWorkerRestart`-Callback →
   `Program.cs` fährt denselben Shutdown-Pfad wie `worker.shutdown` und
   beendet den Prozess; der ApiServer erkennt die verschwundene Pipe und
   startet den Worker über seine bestehende Supervisor-Logik neu — das ist
   NICHT Teil dieses Projekts).
5. **ONE_WORKER_RESTART → LOCKED_FAULT** bei weiterem Fehlschlag: keine
   automatischen Resets/Restarts mehr, `recoveryState="locked_fault"`,
   `ManualReset()` (IPC `camera.recovery.reset`) setzt zurück auf
   `SINGLE_RECOVERY`.
   Restart-Breadcrumb-Datei (JSON, 1h TTL, z. B.
   `camera_recovery_restart.json` neben der Exe) verhindert Restart-Loops
   über Prozessgrenzen hinweg: tritt derselbe Fehler kurz nach einem
   Neustart erneut auf, direkt nach `LockedFault` springen statt erneut die
   volle Kette zu durchlaufen.
6. Backoff/Zähler NICHT zurücksetzen, nur weil die Kamera wieder in der Liste
   auftaucht — erst nach echtem Frame-/Capture-Erfolg zurücksetzen.
   `SetLiveViewDesired(bool)` / `LiveViewDesired` merkt die Nutzerabsicht über
   Reconnects hinweg.

Unforced Verlust (Kamera einfach weg, kein MTP-busy) nutzt den einfacheren
alten Pfad: fixer 2.5s-Retry ohne Circuit Breaker.

### `TargetedUsbReset.cs` (Referenz — NICHT portierbar)
Windows-only: WMI (`Win32_PnPEntity`) + `cfgmgr32`
(`CM_Locate_DevNodeW`/`CM_Disable_DevNode`/`CM_Enable_DevNode`), PnP-Zyklus für
genau den per Seriennummer gefundenen Devnode. **Für Linux: entfällt
ersatzlos im Prozess.** Dokumentieren: echter USB-Bus-Reset müsste außerhalb
der Anwendung erfolgen (z. B. udev-Regel + `/sys/bus/usb/devices/.../authorized`
toggeln, oder `usbreset`-artiges Tool) — bewusst NICHT implementiert, da ohne
hartcodierte Geräte-IDs und ohne Root-typische Rechte auf
`/sys/bus/usb/...` nicht sicher automatisierbar; die Spec verlangt explizit,
das nur zu tun, wenn es ohne hardcodierte IDs sicher möglich ist.

### `Ipc/BridgeWorkerAdapter.cs` (Referenz — dünne IPC-Orchestrierung)
- Eigenes `_gate` (SemaphoreSlim 1,1) serialisiert die meisten Operationen.
- `_captureInFlight`-Flag weist parallele Captures SOFORT zurück
  (`BridgeErrorException(DeviceBusy,"capture already in progress")`), noch
  bevor auf `_gate` gewartet wird.
- `GetStatusAsync` liest NUR Cache/Zähler (nie den eigentlichen
  Kamera-Call-Pfad) → bleibt auch bei hängender Kamera sofort antwortbar.
- `ThrowIfRecoveryBlocksCameraOps()` wirft `DeviceBusy`, wenn Watchdog-State
  `Cooldown`/`LockedFault` ist — blockiert `StartLiveViewAsync` und Capture
  davor, den Circuit Breaker zu umgehen.
- `CaptureToFileAsync`: Zielpfad bauen (absolut übernehmen; relativ unter
  `DefaultCaptureFolder` aufhängen; ohne Angabe Auto-Name
  `pb_<timestamp>.jpg`), Watchdog während Capture deaktivieren,
  `CaptureWithBusyRecoveryAsync` (fängt "busy", macht GENAU einen
  `TryHardRecoverAsync` + einen Retry), danach `WaitForFileStableAsync`
  (pollt Dateigröße/Lock-Stabilität, 5s Timeout) + 250ms Delay.
- `CaptureJpegAsync` = `CaptureToFileAsync` auf Temp-Datei → Bytes lesen →
  Datei löschen.
- `RefreshAsync`: Timeout aus `RefreshRequestDto.TimeoutMs` (Default 4000ms),
  Watchdog währenddessen deaktiviert, bei Überschreitung
  `TimeoutException("refresh_timeout")` → `ErrorCodes.RefreshTimeout`.

## 3. gphoto2-CLI-Mapping

| Fähigkeit | gphoto2-Befehl | Hinweis |
|---|---|---|
| Geräte auflisten | `gphoto2 --auto-detect` | Model + Port (USB-Pfad als Pseudo-Serial, falls keine echte Serial auslesbar) |
| Zusammenfassung/Serial | `gphoto2 --summary` | Enthält oft Serial-Nummer im Freitext — parsen, Fallback auf Port-String |
| Settings lesen | `gphoto2 --get-config iso\|shutterspeed\|aperture\|whitebalance\|exposurecompensation` | Zeilen `Current:` und `Choice: N <wert>` parsen |
| Settings schreiben | `gphoto2 --set-config <name>=<wert>` | Mehrere Settings in einem Aufruf kombinierbar (`--set-config a=1 --set-config b=2`) |
| Capture → Datei | `gphoto2 --capture-image-and-download --filename <pfad>` | Pfad exakt wie von `CaptureRequestDto` übernehmen, keine Windows-Umschreibung |
| Capture JPEG (in-memory) | wie oben auf Temp-Datei, dann Bytes lesen + Temp-Datei löschen | wie Windows-Pendant (gleiches Muster) |
| LiveView | `gphoto2 --capture-movie --stdout` (langlebiger Prozess, MJPEG-artiger Bytestrom) | Frames per SOI/EOI (`0xFFD8`...`0xFFD9`) aus dem Stream trennen, wie `LiveViewPump` es mit `LiveViewData.ImageData` tut. Fallback: wiederholte `--capture-preview --filename -` Einzelaufrufe, falls `--capture-movie` von der Kamera/dem Treiber nicht unterstützt wird (Erkennung über Exit-Code/stderr) |
| Busy/Retry | Exit-Code ≠ 0 + stderr enthält "Could not claim the usb device" / "Device busy" | Gleiches exponentielles Backoff-Muster wie `RetryBusyAsync` im Original |
| Hard-Reconnect | `gphoto2 --auto-detect` erneut | Kein Geräte-Reset nötig/möglich im Prozess (siehe oben) |
| ISO/Shutter/Blende/WB/Exposure Options | `Choice:`-Zeilen aus `--get-config` | 1:1 auf `*Options`-Listen der DTOs |

Alle `gphoto2`-Aufrufe ausschließlich über `ProcessStartInfo` +
`ArgumentList` (NIE zusammengesetzte Shell-Strings, NIE ungeprüfte
Nutzerwerte direkt interpoliert) — Pflichtvorgabe aus
`Convert_toLinux_Worker.md`.

## 4. Neues Projekt — Dateiliste

`WorkerLinux/Photobox.CameraBridge.Gphoto2/` — `net8.0`,
`RuntimeIdentifiers linux-x64;linux-arm64`, `OutputType Exe`, headless
(kein WinForms). `AssemblyName CameraWorker` (konsistent zum
Windows-Pendant).

- **`Program.cs`** — CLI-Flags analog `StartupOptions.cs`
  (`--log[=pfad]`, `--fps=`, `--select=`/`--camera=`, `--auto-refresh`/
  `--auto-select`/`--auto-liveview`, `--one-instance`; `--headless` unterdrückt
  die Qt-Oberfläche aus `ui/`, Tray-Flags sind no-op), lädt
  `appsettings.json`, startet `GphotoCameraHost`, `GphotoUsbWatchdog`,
  `BridgeIpcServer` mit identischem Pipe-Namen-Resolving inkl.
  `\\.\pipe\`-Normalisierung. Debug-CLI-Parität (`capture-default`/
  `capture-user`, dieselben Flags wie im Original) replizieren.
- **`Ipc/BridgeIpcServer.cs`, `Ipc/IBridgeWorker.cs`, `Ipc/IpcJson.cs`** —
  net8.0-native Kopie der gleichnamigen Dateien aus
  `Worker/Photobox.Bridge.WorkerIpc` (fachlich 1:1 identisch, siehe Abschnitt 0
  zur Begründung, warum kopiert statt referenziert).
- **`Core/GphotoCli.cs`** — Prozess-Wrapper (`ProcessStartInfo`+
  `ArgumentList`, Timeout/Cancellation, stdout/stderr-Capture,
  Config-Parsing).
- **`Core/GphotoCameraHost.cs`** — fachliches Äquivalent zu `CameraHost.cs`
  (siehe Abschnitt 2), implementiert gegen `GphotoCli`.
- **`Core/GphotoLiveViewPump.cs`** — `--capture-movie --stdout`-Streaming,
  Frame-Split per SOI/EOI, Throttling auf `TargetFps`, Watchdog/`Stuck`-Event
  wie Referenz.
- **`Core/FrameHub.cs`** — 1:1-Kopie der Referenzklasse (keine Windows-Deps
  im Original; bewusst dupliziert statt per Projektreferenz geteilt, damit
  der Windows-Worker unangetastet bleibt).
- **`Core/GphotoUsbWatchdog.cs`** — Circuit-Breaker-Neuimplementierung exakt
  nach Abschnitt 2 / `CAMERA_RECOVERY_CIRCUIT_BREAKER.md`, mit Breadcrumb-Datei
  und `RequestWorkerRestart`-Callback.
- **`Core/AppSettings.cs` / `AppSettingsLoader.cs`** — eigene, schlanke
  Kopie, `defaultCaptureFolder` relativ zu `AppContext.BaseDirectory`
  (Linux-Default z. B. `captures/`, kein `C:\...`).
- **`Ipc/BridgeWorkerAdapter.cs`** — implementiert `IBridgeWorker` komplett
  gegen `GphotoCameraHost`/`GphotoUsbWatchdog`, inkl. aller Edge-Cases aus
  Abschnitt 2 (Fast-Reject bei Capture, genau ein Recovery-Retry,
  Pfadauflösung, `WaitForFileStableAsync`, Fehlercode-Mapping).
- **`build_amd.sh`** / **`build_arm.sh`** — Muster wie
  `APIServer/build_amd.sh` / `CameraBridgeCli/build_amd.sh`:
  ```bash
  dotnet publish Photobox.CameraBridge.Gphoto2.csproj \
    --configuration Release --runtime linux-x64 --self-contained true \
    -p:PublishSingleFile=true -p:DebugType=None \
    --output artifacts/linux-x64
  chmod +x artifacts/linux-x64/CameraWorker
  ```
  (arm64-Variante analog), LF-Zeilenenden.
- **`README.md`/`spec.md`/`AGENTS.md`** im Unterordner des Projekts selbst
  (sobald das Projekt angelegt wird) — Installationsanleitung
  (`gphoto2`/`libgphoto2`, udev-Regeln, `plugdev`-Gruppe), Pipe-Kompatibilität,
  bekannte Einschränkungen.

## 5. Bekannte/zu dokumentierende Einschränkungen

- Kein harter USB-Bus-Reset im Prozess (Abschnitt 2/`TargetedUsbReset`).
- Konkrete Kamera-Kompatibilität: `Worker/Photobox.CameraBridge/config/camera-map.json`
  nennt Nikon Z6/Z8 (`CameraControl.Devices.Nikon.NikonZ6`/`NikonZ7`-Treiber
  für Z8!) sowie einen Nikon-Default-Treiber `NikonD600Base`; Canon läuft über
  EDSDK (konkretes Modell nicht in dieser Codebasis dokumentiert — nur
  `dlls/DLLS_INFO.txt` referenziert `EDSDK.dll`/`EdsImage.dll`). libgphoto2-
  Unterstützung ist für Canon EOS i. d. R. sehr gut (inkl. LiveView), für
  Nikon Z6 gut, für Nikon Z8 (sehr neues Modell) potenziell lückenhaft je nach
  installierter `libgphoto2`-Version. Ohne Hardware/Linux-Umgebung hier nicht
  verifizierbar — explizit als "vor Ort mit `gphoto2 --auto-detect`/
  `--list-config` zu prüfen" dokumentieren statt stillschweigend
  Funktionstüchtigkeit anzunehmen.
- **Nikon D3300** (eigener Treiber `Worker/CameraControl.Devices/Nikon/NikonD3300.cs`
  im Windows-Worker vorhanden, produktiv im Einsatz) ist in libgphoto2 als
  etabliertes, seit Jahren unterstütztes Consumer-DSLR-Modell gelistet;
  Capture und Standard-Settings (ISO/Verschlusszeit/Blende/WB) sind laut
  offizieller libgphoto2-Kameraliste zu erwarten, LiveView über
  `--capture-movie`/`--capture-preview` bei Nikon-DSLRs dieser Klasse
  typischerweise nur eingeschränkt bzw. je nach `libgphoto2`-Version
  unterschiedlich gut unterstützt — vor Ort mit `gphoto2 --auto-detect` /
  `--list-config` / `--capture-movie` am Zielgerät zu verifizieren. Diese
  Prüfung ist **nicht essenziell** für den Projektumfang: Vorrang hat die
  generische, herstellerunabhängige Breitenkompatibilität (siehe unten),
  die D3300 automatisch mitabdeckt, ohne modellspezifischen Sonderfall im
  Code.
- **Breitenkompatibilität (Vorrang gegenüber Einzelmodell-Prüfung):** Die
  Kamera-Schicht ist generisch gegen die libgphoto2-Konfigurationsabstraktion
  zu implementieren (keine Hartkodierung auf ein Modell/einen Hersteller).
  Laut offizieller libgphoto2-Support-Liste (http://www.gphoto.org/proj/libgphoto2/support.php)
  gilt grob: Canon EOS (PTP-basiert) — sehr breite Unterstützung inkl.
  Capture und Preview/LiveView bei den meisten EOS-Modellen; Nikon DSLR/Z —
  breite Capture-Unterstützung, LiveView modellabhängig; Sony Alpha/ILCE —
  PTP-basiert unterstützt, LiveView-Umfang je Modell/Firmware
  unterschiedlich; Fujifilm X-Serie — seit mehreren libgphoto2-Versionen
  zunehmend gut unterstützt (Capture, teils LiveView); Olympus/OM System —
  ältere PEN/OM-D-Modelle gut unterstützt, neuere OM-System-Modelle ggf.
  lückenhaft; Panasonic Lumix — PTP-Grundunterstützung, LiveView stark
  modellabhängig; Pentax — PTP-basierte Modelle grundsätzlich unterstützt,
  Funktionsumfang geringer als Canon/Nikon. Diese Einschätzungen sind ohne
  Testgeräte nicht abschließend verifizierbar und müssen je Zielmodell vor
  Produktivbetrieb mit `gphoto2 --auto-detect`/`--list-config` auf dem
  Zielgerät geprüft werden; README.md/spec.md dokumentieren das als
  generelle Vorgabe statt einer Modell-für-Modell-Garantie.
- `--capture-movie` wird nicht von jeder Kamera unterstützt — Fallback auf
  `--capture-preview`-Polling dokumentieren; falls beides fehlschlägt: klarer
  Fehlercode statt stillem Teilerfolg (Spec-Vorgabe).
- `camera-map.json`-Overrides (Treiber-Routing) haben unter gphoto2 keine
  Entsprechung, da libgphoto2 Kameras selbst über eigene camlibs erkennt.

## 6. Nicht im Scope

- `Worker/Photobox.CameraBridge/*` und alle SDK-Projekte — unverändert.
- Kein Build/Publish/Test wird im Rahmen dieses Plans ausgeführt.
- Die eigentliche Implementierung (Code-Dateien in
  `WorkerLinux/Photobox.CameraBridge.Gphoto2/`) ist NICHT Teil dieses
  Plan-Dokuments, sondern folgt als nächster Schritt — dieser Plan ist dafür
  die vollständige, eigenständig verwendbare Grundlage.
