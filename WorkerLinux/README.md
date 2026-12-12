# WorkerLinux — libgphoto2 CameraWorker für Linux

Dieses Verzeichnis enthält (bzw. wird enthalten: siehe Status unten) einen
zum Windows-`CameraWorker` (`Worker/Photobox.CameraBridge`) IPC-kompatiblen
Kamera-Worker für Linux (`linux-x64` und `linux-arm64`, inkl. 64-Bit
Raspberry Pi OS), auf Basis von `libgphoto2`/`gphoto2`.

## Status

Aktuell liegen hier die Planungs- und Spezifikationsdokumente
([spec.md](spec.md), [plan.md](plan.md), [AGENTS.md](AGENTS.md)). Der
C#-Projektcode (`Photobox.CameraBridge.Gphoto2/`) wird im nächsten Schritt
nach diesem Plan implementiert, ohne den produktiven Windows-Worker
anzufassen.

## Warum ein eigenes Projekt

Der bestehende Windows-Worker steuert Kameras über Canon EDSDK, das
digiCamControl-Nikon-SDK und WIA — reiner Windows-Code (P/Invoke auf
Windows-DLLs, COM, WMI, `cfgmgr32`, WinForms-Message-Pump für SDK-Callbacks).
Das ist nicht nach Linux portierbar. Statt den bestehenden Build per
Multi-Targeting umzubauen (Risiko für den produktiven Windows-Pfad), entsteht
ein eigenständiges neues Projekt, das denselben IPC-Vertrag gegenüber dem
bereits Linux-fähigen `APIServer` erfüllt — analog zum bereits bestehenden
Muster `CameraBridgeCli` (eigenständiges Projekt statt Umbau eines
bestehenden).

## Abhängigkeiten (Zielsystem)

- Die Builds enthalten `gphoto2`, seine Bibliotheken sowie Kamera- und I/O-Module.
  Ohne den mitgelieferten Ordner verwendet der Worker `gphoto2` aus dem `PATH`.
- udev-Regeln für den jeweiligen Kameratyp, damit der Dienstbenutzer ohne
  root auf das USB-Gerät zugreifen kann (üblicherweise Mitgliedschaft in der
  `plugdev`-Gruppe plus die von `libgphoto2` mitgelieferten udev-Regeln).
- .NET 8 Runtime ist **nicht** nötig für den Betrieb — die Build-Skripte
  erzeugen self-contained Single-File-Executables.

## Kamera-Backends

| Wert | Verhalten |
|---|---|
| `auto` (Default) | sucht DSLRs (gphoto2) und Webcams (V4L2); DSLRs stehen vorne |
| `gphoto2` | nur DSLRs |
| `v4l2` | nur Webcams |

Einstellbar über die Umgebungsvariable `PHOTOBOX_CAMERA_BACKEND` (Vorrang) oder
`"cameraBackend"` in `appsettings.json`. Ohne Angabe gilt `auto`, der APIServer
muss nichts übergeben.

Nach einem Verbindungsfehler wählt der Watchdog nur dieselbe Kamera wieder aus.
Ist beim Start keine DSLR angeschlossen, wird in `auto` eine Webcam gewählt und
bleibt ausgewählt. Für den Produktivbetrieb ohne Webcam `gphoto2` setzen.

Webcams müssen MJPEG liefern. Der Benutzer braucht Zugriff auf `/dev/video*`
(`sudo usermod -aG video $USER`). `v4l2-ctl` liegt den Builds in `v4l-utils/`
bei. Einstellungen für ISO, Verschlusszeit, Weißabgleich, Blende und Belichtung
gibt es für Webcams nicht. LiveView läuft mit 640x480, Aufnahmen mit bis zu
1920x1080.

## Build

```bash
./build_amd.sh   # linux-x64
./build_arm.sh   # linux-arm64
```

Kopiere aus `artifacts/linux-x64/` (AMD64) bzw. `artifacts/linux-arm64/` (ARM64)
die Dateien `CameraWorker`, `appsettings.json`, `camera-ui`, `camera-ui.json`
und die vollständigen Ordner `gphoto2/` und `v4l-utils/` gemeinsam ins Release.
Der Worker findet alles neben der Programmdatei. `./pack.sh` packt beide
Architekturen nach `artifacts/worker-linux.tar.gz`; erst unter Linux entpacken,
damit Symlinks und Ausführrechte erhalten bleiben. Ein expliziter `gphotoBinary`-Pfad in der Konfiguration
hat Vorrang.

Für das Bundle lädt das Build-Skript Debian-Pakete über APT und entpackt sie
in den Ausgabeordner. Der Build-Rechner braucht Paketindizes für die
Zielarchitektur und Zugriff auf die Paketquellen. Verwende Paketquellen, die
zur Linux-Version des Zielsystems passen. Systemloader und glibc kommen vom Zielsystem.
Die hier erzeugten Bundles aus Debian 13 benötigen glibc 2.38 oder neuer.

## Bedienoberfläche

`camera-ui` (Qt 6, Quellcode in `ui/`) bietet Kameraauswahl, LiveView, FPS,
Einstellungen, Aufnahme und Log. Sie spricht nur den vorhandenen IPC-Vertrag.

- `./CameraWorker` startet Worker und Oberfläche, sofern ein Display vorhanden
  ist. Nach dem Schließen des Fensters läuft der Worker headless weiter. Mit
  `./CameraWorker ui` lässt sich die Oberfläche wieder öffnen.
- `./CameraWorker --headless` (so startet ihn der `APIServer`) zeigt keine UI.
- `./CameraWorker ui` öffnet die Oberfläche zu einem bereits laufenden Worker.
  Das Worker-Log erscheint dabei nicht, nur die Meldungen der UI.

Blende und Belichtungskorrektur werden nur angezeigt, weil `settings.set` sie
nicht übernimmt.

Die Qt-Laufzeit steht in `camera-ui.json` neben dem Worker (relative Pfade
beziehen sich auf den Worker-Ordner). Fehlen die Ordner, gilt das Qt des
Systems. Der Build schreibt die Datei neu; andere Pfade lassen sich dabei über
`QT_LIB_DIR` und `QT_PLUGIN_DIR` setzen. Zum Bauen werden CMake und
`qt6-base-dev` für die Zielarchitektur benötigt.

`build_amd.sh` und `build_arm.sh` bauen die UI über `build_ui.sh` mit. Qt liegt
nicht im Ordner `artifacts/`: Die Standardpfade in `camera-ui.json` zeigen auf
die Qt-Laufzeit des Launchers (`launcher/lib/...`, `launcher/plugins/...`). Wird
der Worker ohne Launcher kopiert, muss Qt 6 auf dem Zielsystem installiert sein.

## Webcam unter WSL

WSL2 sieht USB-Webcams erst nach dem Durchreichen mit `usbipd` (Windows,
Administrator): `usbipd bind --busid <BUSID>` einmalig, danach
`usbipd attach --wsl --busid <BUSID>`. Der Benutzer muss zur Gruppe `video`
gehören.

## Konfiguration / Pipe-Kompatibilität

Der Pipe-Name muss exakt mit `Bridge.PipeName` des `APIServer` übereinstimmen.
Legacy-Notation `\\.\pipe\<name>` wird akzeptiert und intern normalisiert.
Details zum vollständigen IPC-Vertrag: [spec.md](spec.md).

## Bekannte Einschränkungen

- Kein harter USB-Bus-Reset im Prozess (keine sichere, allgemeine
  Linux-Entsprechung zum Windows-`TargetedUsbReset` ohne hartcodierte
  Geräte-IDs) — Recovery darüber hinaus erfolgt über udev/systemd bzw. die
  Betriebsumgebung.
- Konkrete Kamera-Kompatibilität (insbesondere sehr neue Modelle) ist in
  dieser Entwicklungsumgebung ohne Hardware/Linux-Laufzeit nicht
  verifizierbar und muss vor Produktivbetrieb mit `gphoto2 --auto-detect`
  und `gphoto2 --list-config` auf dem Zielgerät geprüft werden.
- LiveView benötigt Kamera-/Treiber-Unterstützung für `gphoto2
  --capture-movie`; ohne das liefert der Worker einen klaren Fehlercode statt
  eines stillen Teilerfolgs.

Siehe [spec.md](spec.md) für den vollständigen Kompatibilitätsvertrag und
[plan.md](plan.md) für das detaillierte Referenzverhalten und die
gphoto2-Befehlszuordnung.
