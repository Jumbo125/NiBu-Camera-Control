# Photobox.CameraBridge.Gphoto2 — CameraWorker für Linux

IPC-kompatibler Ersatz für den Windows-`CameraWorker`
(`Worker/Photobox.CameraBridge`), implementiert gegen `libgphoto2` über die
`gphoto2`-CLI. Siehe [../spec.md](../spec.md) und [../plan.md](../plan.md) für
den vollständigen Vertrag/Implementierungsplan.

## Abhängigkeiten (Zielsystem)

- Die Builds enthalten `gphoto2` und `libgphoto2` im Ordner `gphoto2/`.
  Ohne Bundle kann der Worker eine Systeminstallation verwenden.
- udev-Regeln für den jeweiligen Kameratyp, damit der Dienstbenutzer ohne
  root auf das USB-Gerät zugreifen kann (üblicherweise Mitgliedschaft in der
  `plugdev`-Gruppe plus die von `libgphoto2` mitgelieferten udev-Regeln,
  z. B. `/lib/udev/rules.d/*libgphoto2*` bzw. `69-libgphoto2.rules`).
- .NET 8 Runtime ist **nicht** nötig für den Betrieb — die Build-Skripte
  erzeugen self-contained Single-File-Executables.

## Build

```bash
./build_amd.sh   # linux-x64  -> artifacts/linux-x64/
./build_arm.sh   # linux-arm64 -> artifacts/linux-arm64/
```

Führe die Befehle in `WorkerLinux/` aus. Kopiere `CameraWorker`,
`appsettings.json` und den Ordner `gphoto2/` gemeinsam ins Release.

## Start

```bash
./CameraWorker --log --auto-liveview --fps=20
```

CLI-Flags (siehe `Core/StartupOptions.cs`): `--log` / `--log=<pfad>` ·
`--fps=<n>` · `--select=<id>` / `--camera=<id>` / `--serial=<serial>` ·
`--auto-liveview` / `--no-auto-liveview` · `--no-auto-refresh` ·
`--no-auto-select` · `--one-instance`. `--headless`/`--tray`/`--no-tray` aus
dem Windows-Original werden akzeptiert, aber als no-op ignoriert (kein UI auf
Linux).

Debug-CLI (Parität zum Windows-Original, kein IPC nötig):

```bash
./CameraWorker capture-default --file test.jpg
./CameraWorker capture-user --iso 400 --shutter "1/125" --path /tmp/out.jpg
```

## Konfiguration (`appsettings.json`, neben der Exe)

```json
{
  "pipeName": "Photobox.CameraBridge.CommandPipe",
  "liveViewFps": 20,
  "keepAliveSeconds": 60,
  "defaultCaptureFolder": "captures",
  "gphotoBinary": "gphoto2"
}
```

- `pipeName`: muss exakt mit `Bridge.PipeName` des `APIServer` übereinstimmen.
  Legacy-Notation `\\.\pipe\<name>` wird akzeptiert und intern normalisiert.
- `defaultCaptureFolder`: relative Pfade werden relativ zu
  `AppContext.BaseDirectory` aufgelöst (nicht relativ zum aktuellen
  Arbeitsverzeichnis).
- `gphotoBinary`: Bei Standardwert `gphoto2` bevorzugt der Worker das Bundle neben `CameraWorker`. Ein expliziter Pfad wählt eine andere Installation.

## IPC-Vertrag

Identisch zum Windows-Worker — siehe [../spec.md](../spec.md) Abschnitt
"Compatibility requirements". Alle Commands, DTO-JSON-Feldnamen und
Fehlercodes aus `Photobox.Bridge.Shared` sind unverändert.

## Bekannte Einschränkungen

- **Kein harter USB-Bus-Reset im Prozess.** Ein Reconnect bedeutet hier
  ausschließlich erneutes `gphoto2 --auto-detect` (Re-Enumeration), keinen
  gezielten PnP-/USB-Reset wie beim Windows-Pendant (`TargetedUsbReset`) — das
  hat keine sichere, allgemeine Linux-Entsprechung ohne hartcodierte
  Geräte-IDs. Ein echter USB-Bus-Reset muss über udev-Regeln/systemd bzw. die
  Betriebsumgebung erfolgen.
- **LiveView** ist ein Preview-Capture-Poll-Loop (wie beim Windows-Original,
  kein echtes Video-Streaming-API in gphoto2): primär
  `gphoto2 --capture-movie --stdout` (MJPEG-artiger Bytestrom, SOI/EOI-Split),
  Fallback auf wiederholte `--capture-preview --filename -`-Einzelaufrufe,
  falls die Kamera/der Treiber `--capture-movie` nicht unterstützt. Liefert in
  diesem Fall einen Log-Hinweis statt stillschweigend zu scheitern.
- **`settings.set` übernimmt nur ISO/Shutter/Weißabgleich**, nicht
  Blende/Exposure — das ist eine 1:1 übernommene Eigenheit des
  Windows-`BridgeWorkerAdapter` (siehe `Worker/Photobox.CameraBridge/Ipc/BridgeWorkerAdapter.cs`),
  keine neue Linux-Einschränkung. Blende/Exposure lassen sich weiterhin über
  `capture` mit `applySettings=true` pro Aufnahme setzen.
- **Serial-Nummer**: gphoto2 liefert keine Seriennummer über `--auto-detect`;
  sie wird (best effort) aus `gphoto2 --summary` geparst. Liefert die Kamera
  keine Seriennummer im Summary-Text, wird der USB-Port-String als
  Pseudo-Serial verwendet (kann sich bei USB-Neuanstecken ändern).
- **`camera-map.json`** (Modell→Treiber-Override) hat keine Entsprechung:
  libgphoto2 erkennt Kameras selbst über eigene Camlibs.
- Konkrete Kamera-/Treiber-Unterstützung (insbesondere LiveView bei älteren
  Nikon-DSLRs wie der produktiv eingesetzten D3300) ist ohne Testgerät nicht
  verifizierbar — vor Produktivbetrieb `gphoto2 --auto-detect` und
  `gphoto2 --list-config` auf dem Zielgerät prüfen (siehe `../spec.md`).

## Projektstruktur

```
Program.cs                  Einstiegspunkt, CLI-Flags, Startup/Shutdown, Pipe-Name-Resolving
Ipc/BridgeIpcServer.cs       net8.0-native Kopie (Named-Pipe-Protokoll)
Ipc/IBridgeWorker.cs         net8.0-native Kopie
Ipc/IpcJson.cs                net8.0-native Kopie
Ipc/BridgeErrorException.cs  net8.0-native Kopie
Ipc/BridgeWorkerAdapter.cs   implementiert IBridgeWorker gegen GphotoCameraHost
Core/GphotoCli.cs            ProcessStartInfo-Wrapper um die gphoto2-CLI
Core/GphotoCameraHost.cs     Kamera-Steuerung (Refresh/Select/Settings/Capture)
Core/GphotoLiveViewPump.cs   LiveView-Poll-Loop (--capture-movie / --capture-preview)
Core/GphotoUsbWatchdog.cs    Circuit Breaker (CAMERA_RECOVERY_CIRCUIT_BREAKER.md)
Core/FrameHub.cs             1:1-Kopie (plattformneutral)
Core/AppSettings*.cs         appsettings.json-Laden, Linux-Defaults
Core/RingLogger.cs / FileLogSink.cs / JsonUtil.cs / StartupOptions.cs
```
