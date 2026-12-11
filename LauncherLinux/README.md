# NiBu Photobooth Launcher für Linux

Der Launcher bietet Start, Stopp und Neustart der Photobox sowie vier Dienst- und HTTP-Statusanzeigen, ein Tray-Menü und Zugriff auf Fotobox und Logs. Unter **Erweitert** liegen Installation, Portbearbeitung, Firewall, Watchdog und die Desktop- und Autostart-Verknüpfungen.

## Build und Installation

Zum Bauen werden CMake ab 3.21, C++17 und die Qt-6-Entwicklungspakete für Widgets und Network benötigt. Im Betrieb brauchen die mitgelieferten Helfer Bash, Python 3, Caddy und eine systemd-Benutzersitzung. Der Kiosk-Autostart verwendet zusätzlich `curl`, die optionalen Firewall-Aktionen verwenden UFW.

- `./LauncherLinux/build_amd.sh` baut AMD64 und schreibt nach `artifacts/linux-amd64`.
- `./LauncherLinux/build_arm.sh` baut ARM64 und schreibt nach `artifacts/linux-arm64`. Auf Debian AMD64 nutzt es den ARM64-Cross-Compiler und die Qt-Entwicklungspakete für beide Architekturen.

CMake legt die Dateien aus [Skripte](Skripte/) beim Installieren unter `launcher/` neben dem Programm ab. Für einen bestehenden Build lässt sich das Installationsziel mit `cmake --install <Build-Ordner> --prefix <Zielordner>` ändern.

```bash
./nibu-launcher --root /pfad/zur/photobox
```

Ohne `--root` verwendet der Launcher den Ordner der Programmdatei. Liegt dort ein eigenes Skript unter `<Photobox>/launcher/`, hat es Vorrang vor dem mitgelieferten Skript. Die Helfer können auch im Terminal mit `--root /pfad/zur/photobox` aufgerufen werden.

## Linux-Laufzeit

| Pfad relativ zur Photobox | Inhalt |
| --- | --- |
| `Caddy/Caddyfile` | Caddy-Konfiguration. Der Start übergibt `CADDY_PORT`, `BRIDGE_PORT` und `PY_PORT` an Caddy. |
| `booth/watchdog/_health.txt` | Statische Healthcheck-Datei mit `OK` |
| `booth/tools/python_portable/` | `python_server.py`, `watchdog_server.py` und `server_config.json`. Eine vorhandene `.venv/bin/python` hat Vorrang. |
| `booth/tools/camerabridge/APIServer/` | Linux-Build `Photobox.Bridge.ApiServer` und `ApiServer_settings.json` |
| `booth/tools/camerabridge/Worker/CameraWorker` | Optionaler Linux-Kamera-Worker für den automatischen Start über die Bridge |
| `fotobox-qtwebengine-host` | Optionaler Fotobox-Browser. Alternativ öffnet der Launcher die Caddy-URL im Standardbrowser. |
| `logs/` | Dienstlogs und `launcher_watchdog.log` |
| `launcher/ui/` | Optionale Sprachdateien `strings.<code>.json` im bisherigen Windows-Format |

Die Installation setzt die ausgewählten Ports in den vorhandenen JSON-Konfigurationen. Dabei bleiben andere Einstellungen und ein vorhandener Rescue-Schlüssel erhalten. Fehlt der Schlüssel, wird einer erzeugt. Die Standardports sind 8050 für Caddy, 8052 für die Bridge, 8053 für Python und 8054 für Rescue. Die Healthchecks verwenden `/watchdog/_health.txt` und `/pyapi/ping` über Caddy, `/api/status` an der Bridge und `/ping` am Rescue-Server.

## Windows-Aktionen und Linux-Gegenstücke

| Windows | Linux |
| --- | --- |
| `install.bat`, `copy_original_config.ps1`, `read_ports.ps1` | `install.sh` prüft die Linux-Laufzeitdateien, setzt die vier Ports und installiert den Watchdog. `configuration.py` verarbeitet die JSON-Dateien. Die Booth-Daten bleiben an ihrem Platz. |
| `uninstall.bat` | `uninstall.sh` entfernt den Watchdog-Dienst und stoppt das Backend. Die getrennte Firewall-Aktion entfernt die Photobox-Regel. |
| `edit_ports.bat`, `check_install.bat` | `edit_ports.sh --caddy PORT` aktualisiert Caddy-Port und lokale Bridge-Ursprünge. Nach einer Änderung das Backend neu starten und eine gegebenenfalls eingerichtete Firewall-Freigabe aktualisieren. `check_install.sh` prüft Dateien, Ports und Rescue-Konfiguration. |
| `start.bat`, `stop.bat`, Debug-Start | `backend-control.sh start [--debug]` bzw. `backend-control.sh stop` verwaltet die vier systemd-Benutzerdienste. Die Launcher-Schaltflächen koordinieren zusätzlich die Watchdog-Pause. |
| `start_only_web.bat`, `start_dev.bat` | `backend-control.sh web` startet nur Caddy neu. Der Entwicklungsstart verwendet `backend-control.sh start --debug`. |
| `task_install`, `task_start`, `task_stop`, `task_uninstall`, `check_task` | Gleichnamige `.sh`-Aufrufe verwalten den persistenten systemd-Watchdog. Der Dienst startet das Backend bei Bedarf und überwacht die vier Healthchecks. |
| `open_app.bat`, Kiosk-Start, Desktop-Shortcut | `open_app.sh`, `kiosk_wait_and_start.sh` und vom Launcher erzeugte `.desktop`-Dateien. Beim Desktop-Autostart wartet der Kiosk-Helfer auf Caddy und die Python-API. |
| Windows-Firewall-Skripte | `firewall_install.sh`, `check_firewall.sh`, `firewall_uninstall.sh` für aktives UFW. Die Freigabe betrifft den Caddy-TCP-Port. |
| `unblock.bat`, Edge- und Windows-Systemeinstellungen | Entfallen unter Linux. |

Der Watchdog-Dienst wird für den aktuellen Benutzer eingerichtet. Für einen Backend-Start schon beim Booten ohne Anmeldung kann auf dem Zielgerät `loginctl enable-linger BENUTZER` aktiviert werden. Der Kiosk-Browser braucht eine grafische Anmeldung. [systemd loginctl](https://freedesktop.org/software/systemd/man/latest/loginctl.html)

## Firewall und eigene Skripte

Die Firewall bleibt eine eigene, ausdrückliche Aktion. UFW muss bereits aktiv sein. Die Skripte markieren die vom Launcher hinzugefügten Regeln und entfernen bei der Deinstallation diese markierten Regeln. Die Firewall-Installation aktualisiert eine alte markierte Freigabe nach einem Portwechsel. [UFW-Handbuch](https://manpages.ubuntu.com/manpages/noble/man8/ufw.8.html)

Die Aktionen können im Terminal mit Administratorrechten ausgeführt werden. Für die Launcher-Schaltflächen kann `pkexec` pro Aktion unter `[elevation]` aktiviert werden. Dafür nur vertrauenswürdige, administrativ verwaltete Skripte verwenden.

```ini
[elevation]
firewall_install=true
firewall_uninstall=true
# check_firewall=true

[watchdog]
status_interval_ms=5000

[timeouts]
caddy_ms=1200
bridge_ms=5000
python_ms=2000
watchdog_ms=1200

[backend]
# target=photobox.target
# api_binary=booth/tools/camerabridge/APIServer/Photobox.Bridge.ApiServer

[app]
program=fotobox-qtwebengine-host
```

Die Datei liegt unter `<Photobox>/launcher/launcher_config.ini`. Eigene `start.sh` und `stop.sh` im Photobox-Ordner können die Standardaktionen ersetzen. Alternativ steuert der Launcher das konfigurierte systemd-Target. Bei gewöhnlichen Skriptaufrufen ist der Photobox-Ordner das Arbeitsverzeichnis und steht in `PHOTOBOX_ROOT`. Bei einem privilegierten Firewall-Aufruf übergibt der Launcher den Pfad zusätzlich als `--root`.

Eigene Installationsskripte erhalten `--caddy PORT --bridge PORT --python PORT --watchdog PORT`. Installationschecks melden Exit 0 für eingerichtet, Exit 1 für fehlende Einrichtung und höhere Exitcodes für Fehler. Firewall- und Watchdog-Checks geben zusätzlich JSON mit `statusCode` aus. Die mitgelieferten Skripte zeigen das erwartete Format.

## Ordner unter Skripte

- `ico/` enthält das NiBu-Symbol. Qt bindet es beim Build in den Launcher ein.
- `ui/` enthält Deutsch und Englisch. Eigene Sprachdateien im Photobox-Ordner haben Vorrang. Dort speichert der Launcher auch die Sprachauswahl in `launcher/ui/lang.txt`.
- `watchdog/` enthält die Vorlage für `_health.txt`. Die Photobox-Installation legt sie bei Bedarf unter `booth/watchdog/` ab.
- Die Dienstlogs entstehen zur Laufzeit unter `<Photobox>/logs/`. Die Konfigurationsskripte erzeugen fehlende dienstrelevante JSON-Dateien direkt am Ziel und ergänzen vorhandene Dateien. Ein mitgelieferter `defaultConfig/`-Ordner wird dafür nicht benötigt.

## Qt-Laufzeit neben dem Launcher

Die Quelldaten liegen direkt unter `LauncherLinux/lib/amd`, `lib/arm`, `plugins/amd` und `plugins/arm`. Mit `./bundle_qt.sh amd` bzw. `./bundle_qt.sh arm` lassen sie sich aus den passenden Qt-Paketen eines Debian-Buildrechners erzeugen. Das Skript sammelt Qt, die Plattformplugins für X11 und Wayland sowie ihre zusätzlichen Bibliotheken. Den Systemloader und die Grafiktreiber liefert das Zielsystem. Die erzeugten Bibliotheken sind Build-Artefakte.

Beim Installieren kopiert CMake das Startskript und die passende Qt-Laufzeit zum jeweiligen AMD64- oder ARM64-Build. Sobald `nibu-launcher`, `launcher/`, `lib/` und `plugins/` im selben Release-Verzeichnis liegen, reicht:

```bash
./start_launcher.sh
```

Der Start wählt `amd` oder `arm` anhand der installierten 64-Bit-Architektur. Der Photobox-Ordner ist standardmäßig der Ordner des Startskripts. Für Tests mit externer Photobox ist `--root /pfad/zur/photobox` weiterhin verfügbar. Watchdog und Verknüpfungen verwenden bei Start über das Skript denselben Einstieg. Ein Release benötigt weiterhin die zur Laufzeit passende `nibu-launcher`-Programmdatei. Die Laufzeitpakete sollten für die älteste unterstützte Linux-Version gebaut werden.
