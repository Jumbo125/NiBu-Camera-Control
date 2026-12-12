# workbook.md — Fortschrittsprotokoll `WorkerLinux`-Implementierung

> Diese Datei hält fest, wo die Implementierung steht, damit jede Session
> (Mensch oder Agent) ohne erneute Vollanalyse weitermachen kann.
> Quelle des Plans: [plan.md](plan.md) (verbindlich für Dateiliste/Verhalten),
> [spec.md](spec.md) (Kurzfassung Vertrag), [AGENTS.md](AGENTS.md) (Scope-Regeln).

Letztes Update: 2026-12-12

## Stand 2026-12-12: UI, Webcam-Backend, Bundles

- **Bedienoberfläche** `camera-ui` (Qt 6, `ui/main.cpp`): Kameraauswahl,
  LiveView, FPS, Einstellungen, Aufnahme, Log; spricht nur den IPC-Vertrag.
  Gestartet über `Core/UiProcess.cs`, wenn ein Display vorhanden ist;
  `--headless` unterdrückt sie, `CameraWorker ui` öffnet sie separat. Gebaut
  mit `build_ui.sh`, Qt-Pfade in `camera-ui.json` (siehe README.md).
- **Kamera-Backends** `auto` (Default), `gphoto2`, `v4l2`: `Core/ICameraCli.cs`,
  `Core/V4l2Cli.cs`, `Core/AutoCameraCli.cs`. Der Watchdog wählt nach Recovery
  nur die zuletzt gewählte Kamera wieder aus.
- **Bundles/Paket:** `bundle_gphoto2.sh`, `bundle_v4l-utils.sh`, `pack.sh`.
- **Offen:** Aufnahme, LiveView und Watchdog mit echter Kamera (DSLR und
  Webcam), Test auf echtem ARM64-Gerät, End-to-End mit dem `APIServer`.

Die Abschnitte darunter beschreiben den Stand vom 2026-12-11; "nicht gebaut"
und "headless ohne UI" sind überholt.

## Status 2026-12-11: ERSTE VOLLSTÄNDIGE IMPLEMENTIERUNG FERTIG — UNGETESTET

Alle in plan.md §4 gelisteten Dateien sind angelegt und beschreiben den
kompletten IPC-Vertrag + Kamera-Backend gegen `gphoto2`-CLI. **Noch nicht**
gebaut/publisht/getestet (laut `Worker/Convert_toLinux_Worker.md` während der
Portierung nicht erlaubt — siehe "Was als Nächstes zu tun ist" unten für den
ersten sinnvollen Schritt in einer neuen Session mit Linux/WSL-Zugriff).

## Aufgabe laut `Worker/Convert_toLinux_Worker.md`

Linux-kompatiblen `CameraWorker` (`libgphoto2`/`gphoto2`-CLI) bauen, der
IPC-kompatibel zum bestehenden Windows-Worker ist.

## Dateiliste (siehe plan.md §4) — Fortschritt

| Datei | Status |
|---|---|
| `Photobox.CameraBridge.Gphoto2.csproj` | ✅ fertig |
| `appsettings.json` (Linux-Default) | ✅ fertig |
| `Ipc/BridgeIpcServer.cs` | ✅ fertig (net8.0-native Kopie) |
| `Ipc/IBridgeWorker.cs` | ✅ fertig |
| `Ipc/IpcJson.cs` | ✅ fertig |
| `Ipc/BridgeErrorException.cs` | ✅ fertig |
| `Ipc/BridgeWorkerAdapter.cs` | ✅ fertig |
| `Core/AppSettings.cs` / `AppSettingsLoader.cs` | ✅ fertig |
| `Core/FrameHub.cs` | ✅ fertig (1:1-Kopie) |
| `Core/RingLogger.cs` / `FileLogSink.cs` / `JsonUtil.cs` | ✅ fertig (net8.0-native Kopien, im Windows-Original plattformneutral) |
| `Core/StartupOptions.cs` | ✅ fertig |
| `Core/GphotoCli.cs` | ✅ fertig |
| `Core/GphotoCameraHost.cs` | ✅ fertig |
| `Core/GphotoLiveViewPump.cs` | ✅ fertig |
| `Core/GphotoUsbWatchdog.cs` | ✅ fertig |
| `Program.cs` | ✅ fertig |
| `build_amd.sh` / `build_arm.sh` | ✅ fertig (LF-Zeilenenden verifiziert) |
| `README.md`/`spec.md`/`AGENTS.md` im Unterordner | ✅ fertig |

## Was NICHT gemacht wurde (bewusst, laut Vorgabe)

- **Kein `dotnet build`/`dotnet publish`/Test ausgeführt.** Der Code wurde nur
  gelesen/manuell gegen die DTO-/Interface-Signaturen geprüft (Grep-Checks auf
  Typ-Konsistenz, keine Windows-Restabhängigkeiten, JSON-Validität von
  `appsettings.json`, LF-Zeilenenden der `.sh`-Dateien, wohlgeformtes
  csproj-XML). **Ein echter Compile-Lauf auf diesem Windows-Dev-PC wurde
  nicht versucht** (User-Vorgabe in dieser Session: nicht bauen) — das muss
  der erste Schritt in einer Session mit `dotnet build` auf Linux/WSL sein.
- Keine Hardware-/Linux-Laufzeitverifikation (kein Testgerät, keine
  Linux-Laufzeitumgebung in dieser Entwicklungsumgebung verfügbar).
- Keine Änderung an `Worker/` oder den Root-`.sln`-Dateien (wie
  `CameraBridgeCli` ist dieses Projekt bewusst nicht in `DEV.sln`/
  `PhotoboxBridge.sln` eingetragen — gleiches Muster).

## Wichtige Architekturentscheidungen (siehe plan.md §0 für Details)

- Eigenständiges `net8.0`-Projekt, `AssemblyName=CameraWorker`, headless.
- `Photobox.Bridge.Shared` per `ProjectReference` (einzige Abhängigkeit auf
  `Worker/`, unverändert).
- `Ipc/*` ist eine **eigene** net8.0-native Kopie von
  `Photobox.Bridge.WorkerIpc` (kein `ProjectReference`, da diese Bibliothek
  aktuell nur `net48` targetiert und es keinen Laufzeitgrund gibt, sie zu
  erweitern — APIServer+Worker laufen immer paarweise auf demselben OS).
- Kamera-Backend: `gphoto2`-CLI ausschließlich über `ProcessStartInfo` +
  `ArgumentList` (`Core/GphotoCli.cs`), keine Shell-Strings.

## Wichtige Verhaltens-Entscheidungen, die beim Weiterarbeiten NICHT verloren gehen dürfen

- Zwei Gates in `GphotoCameraHost` wie im Original: `_captureGate` (Capture
  exklusiv), `_switchGate` (serialisiert Select/Start/Stop).
- `GetStatusAsync` (in `BridgeWorkerAdapter`) liest NUR
  `GphotoCameraHost.GetStatusSnapshot()` — blockiert niemals auf dem
  eigentlichen gphoto2-Aufrufpfad.
- Circuit Breaker (`Core/GphotoUsbWatchdog.cs`) 1:1 nach
  `CAMERA_RECOVERY_CIRCUIT_BREAKER.md`, EINE bewusste Abweichung vom Windows-
  Original: "harter Reconnect" = nur `gphoto2 --auto-detect` erneut, KEIN
  gezielter PnP-/USB-Reset (siehe `TargetedUsbReset`-Hinweis in spec.md —
  Linux hat dafür keine sichere, allgemeine Entsprechung ohne hartcodierte
  Geräte-IDs).
- `BridgeWorkerAdapter.SetSettingsAsync` übernimmt bewusst NUR ISO/Shutter/WB,
  nicht Aperture/Exposure — das ist 1:1 aus dem Windows-`BridgeWorkerAdapter`
  übernommenes (vermutlich unbeabsichtigtes, aber vertragsrelevantes)
  Verhalten, siehe `Worker/Photobox.CameraBridge/Ipc/BridgeWorkerAdapter.cs`.
  NICHT als Linux-Bug reparieren, ohne das im Windows-Original zuerst zu
  klären (siehe AGENTS.md: `Worker/` nur lesend referenzieren).
- LiveView: primär `gphoto2 --capture-movie --stdout` (SOI/EOI-Split in
  `GphotoLiveViewPump.ExtractFrames`), Fallback `--capture-preview
  --filename -`-Polling, wenn `--capture-movie` binnen 5s kein Frame liefert.
  Kein Funktionsverlust ggü. Windows (dort ebenfalls nur Poll-Loop).
- gphoto2-Config-Namen: `iso`, `shutterspeed`, `whitebalance`, `aperture`
  (Fallback `f-number`), `exposurecompensation` — siehe
  `Photobox.CameraBridge.Gphoto2/spec.md`.
- Pipe-Name-Resolving inkl. `\\.\pipe\`-Legacy-Präfix-Normalisierung 1:1 wie
  Windows-`Program.cs` übernommen (`ReadPipeNameFromAppSettingsJson`/
  `NormalizePipeName` in `Program.cs`).
- `DefaultCaptureFolder` wird relativ zu `AppContext.BaseDirectory` aufgelöst
  (`AppSettingsLoader.ResolveCaptureFolder`), Capture-Pfade aus der API
  bleiben unverändert (keine Windows-Pfad-Umschreibung).

## Was als Nächstes zu tun ist (nächste Session mit Linux/WSL-Zugriff)

1. `dotnet build WorkerLinux/Photobox.CameraBridge.Gphoto2/Photobox.CameraBridge.Gphoto2.csproj`
   ausführen und Compile-Fehler fixen (wurde in dieser Session bewusst NICHT
   gemacht — reine Code-Erstellung ohne Compiler-Feedback, also mit
   erwartbaren kleinen Tippfehlern/Signatur-Mismatches zu rechnen).
2. `./build_amd.sh` (und ggf. `./build_arm.sh`, falls ein ARM64-Cross-Toolchain
   verfügbar ist) ausführen, Self-Contained-Single-File-Publish verifizieren.
3. Mit echter Hardware: `gphoto2 --auto-detect` / `--list-config` am
   Zielgerät prüfen (insbesondere Nikon D3300 LiveView-Support), siehe
   spec.md "Explicit external limitation".
4. End-to-End gegen den bereits Linux-fähigen `APIServer` testen (Pipe-Name
   muss übereinstimmen, siehe `appsettings.json`).

## Regeln, die bei jeder Fortsetzung gelten

- **Niemals** `Worker/` verändern (siehe AGENTS.md) — nur lesend referenzieren.
- Jeder `gphoto2`-Aufruf ausschließlich über `ProcessStartInfo`+`ArgumentList`
  (zentral in `Core/GphotoCli.cs`).
- Diese Datei nach jedem weiteren Arbeitsschritt (Build-Fixes, Hardware-Test,
  Feature-Änderung) aktualisieren (Status + "Letztes Update"-Datum).
