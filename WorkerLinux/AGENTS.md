# AGENTS.md

Anweisungen für KI-Agenten (Claude Code etc.), die in diesem Repository arbeiten.

## Scope — wichtigste Regel

Dieses Verzeichnis (`WorkerLinux/`) ist der **einzige** Ort für den
libgphoto2-basierten Linux-CameraWorker. **Gearbeitet wird ausschließlich in
`WorkerLinux/`.**

- **`Worker/` wird NIEMALS verändert — keine Ausnahme, auch nicht additiv,
  auch nicht bei scheinbar unkritischen Dateien (Doku, Configs, Whitespace).**
  Der gesamte Ordner `Worker/` ist der produktive Windows-Worker und läuft in
  Produktion; er wird **ausschließlich lesend** referenziert, um das IPC-/
  Fachverhalten korrekt nachzubilden. Das gilt für alle Unterprojekte ohne
  Einschränkung, u. a. `Worker/Photobox.CameraBridge`,
  `Worker/CameraControl.Devices`, `Worker/Canon.Eos.Framework`,
  `Worker/PortableDeviceLib`, `Worker/Photobox.Bridge.WorkerIpc` und
  `Worker/Photobox.Bridge.Shared`. `APIServer` und Worker laufen immer
  paarweise auf demselben Betriebssystem — es gibt daher keinen Grund, die
  bestehende `net48`-IPC-Bibliothek um ein `net8.0`-Target zu erweitern;
  `WorkerLinux` pflegt stattdessen eine eigene, net8.0-native Kopie von
  `BridgeIpcServer`/`IBridgeWorker`/`IpcJson`.
- Einzige erlaubte Abhängigkeit auf Bestandscode: `Worker/Photobox.Bridge.Shared`
  wird unverändert per `ProjectReference` eingebunden (DTOs/Commands/
  ErrorCodes müssen wortwörtlich identisch bleiben — ein Verweis auf die
  Originalquelle ist dafür zuverlässiger als eine Kopie). Auch das ist
  ausschließlich eine **Referenz**, kein Schreibzugriff.
- Keine Kamera-SDK-Logik (Canon EDSDK, Nikon-SDK, WIA) hier neu einbinden —
  dieses Projekt verwendet ausschließlich `gphoto2`/`libgphoto2`.
  Einzige Ausnahme: das Webcam-Backend `Core/V4l2Cli.cs` (`v4l2-ctl`). Default
  ist `auto` (beide Backends, DSLRs zuerst).
- **Bei offenen Fachfragen** (z. B. "wie verhält sich X im Detail?", "welcher
  Wert ist der Default?"): Antwort ausschließlich durch **Lesen** des
  bestehenden Windows-Codes unter `Worker/` ermitteln (wie macht es die
  Windows-Software?) — niemals durch Ändern oder Ergänzen von `Worker/`.
  Das Ergebnis fließt in `WorkerLinux/plan.md`/`spec.md` ein, nicht in
  `Worker/` selbst.
- Die verbindliche Quelle für den IPC-Vertrag ist [spec.md](spec.md) und der
  Code in `Worker/Photobox.Bridge.Shared`/`Worker/Photobox.Bridge.WorkerIpc`
  (nur lesend referenzieren). Bei Unklarheiten zuerst dort nachsehen, dann
  [plan.md](plan.md) für das vollständige Referenzverhalten des
  Windows-Worker (CameraHost, LiveViewPump, UsbReconnectWatchdog,
  BridgeWorkerAdapter) konsultieren, bevor im Windows-Code selbst gesucht wird.

## Architektur in einem Satz

`APIServer` ↔ Named Pipe (`Photobox.CameraBridge.CommandPipe`, längenpräfixiertes
UTF-8-JSON) ↔ `WorkerLinux`-Prozess ↔ `gphoto2`-CLI-Aufrufe (`ProcessStartInfo`
+ `ArgumentList`) ↔ Kamera.

## Projektprinzipien

- `gphoto2` ausschließlich über `ProcessStartInfo` mit `ArgumentList`
  aufrufen — nie zusammengesetzte Shell-Befehlsstrings, nie ungeprüfte
  Nutzerwerte direkt interpolieren (Pflichtvorgabe, siehe
  `Worker/Convert_toLinux_Worker.md`).
- IPC-Vertrag (Commands, DTO-JSON-Feldnamen, Fehlercodes) ist eingefroren —
  nicht ändern, nur gegen `gphoto2` neu implementieren.
- Capture-Pfade aus der API (`CaptureRequestDto.Path`/`FileName`) unverändert
  behandeln (keine Windows-Pfadumschreibung); relative Pfade relativ zu
  `AppContext.BaseDirectory` auflösen.
- Nicht unterstützte Fähigkeiten (fehlende Kameraeinstellung, kein
  `--capture-movie`-Support) müssen einen stabilen Fehlercode liefern statt
  stillschweigend "erfolgreich" zu sein — und in README.md/spec.md
  dokumentiert werden.
- Der Circuit-Breaker aus `CAMERA_RECOVERY_CIRCUIT_BREAKER.md` (DEV-Root) ist
  verbindliches Sollverhalten für `GphotoUsbWatchdog`, nicht nur Vorbild.
- Code-Kommentare sparsam und auf Deutsch, nur wenn ein WARUM nicht aus dem
  Code selbst hervorgeht (passend zum Stil im Worker-/APIServer-Projekt).

## Build/Test

```bash
dotnet build
./build_arm.sh   # linux-arm64
./build_amd.sh   # linux-x64
```

Laut `Worker/Convert_toLinux_Worker.md` während der eigentlichen Portierungs-
Aufgabe selbst: **nicht bauen, nicht publishen, keine Tests ausführen** —
nur statisch prüfen (JSON-Validität, LF-Zeilenenden der `.sh`-Dateien, keine
verbliebenen Windows-Pfade/APIs, Übereinstimmung mit dem IPC-Vertrag).

## Wenn sich der IPC-Vertrag ändert

1. Betroffene DTOs/Commands in `Worker/Photobox.Bridge.Shared` (nur lesen)
   prüfen.
2. [spec.md](spec.md) und [plan.md](plan.md) aktualisieren.
3. Erst danach `WorkerLinux`-Code anpassen.


## Keine bin/ und obj/ ordner durchsuchen  und analysieren