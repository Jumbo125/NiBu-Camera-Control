# NiBu Photobooth Launcher für Linux

Der Launcher steuert das Photobox-Backend, zeigt den Status der Dienste an und kann die Fotobox im Browser öffnen. Die Oberfläche bietet außerdem Einrichtung, Portbearbeitung, Firewall-Aktionen, Watchdog, Kiosk-Autostart und Zugriff auf die Logs.

## 1. Release auswählen und starten

| Zielsystem | Release | Qt-Ordner |
| --- | --- | --- |
| Linux auf Intel-/AMD-PCs mit 64 Bit, etwa Mint oder Ubuntu | AMD64 | `lib/amd`, `plugins/amd` |
| Raspberry Pi OS **64 Bit** oder Linux auf ARM64 | ARM64 | `lib/arm`, `plugins/arm` |

Das Startskript erkennt die Architektur selbst. Es erwartet die zur Architektur passende Programmdatei unter dem Namen `nibu-launcher`. Raspberry Pi OS mit 32-Bit-Benutzerland wird abgewiesen. Mit `dpkg --print-architecture` lässt sich auf Debian-basierten Systemen prüfen, welches Benutzerland installiert ist.

### Inhalt des Release- und Photobox-Ordners

```text
photobox/
├── start_launcher.sh
├── nibu-launcher
├── launcher/                   Skripte und Daten aus LauncherLinux/Skripte/
│   ├── backend-control.sh
│   ├── install.sh
│   ├── uninstall.sh
│   ├── weitere Helferskripte
│   ├── ui/
│   └── watchdog/_health.txt
├── lib/                        mitgelieferte Qt-Bibliotheken
│   └── amd/ oder arm/
├── plugins/                    Qt-Plugins für X11, Wayland und weitere Funktionen
│   └── amd/ oder arm/
├── Caddy/Caddyfile             Bestandteil der Photobox
├── booth/                      Weboberfläche und Backend-Dateien der Photobox
└── logs/                       entsteht im Betrieb
```

Übernimm aus dem Ausgabeordner der Zielarchitektur die Programmdatei, `start_launcher.sh`, `lib/` und `plugins/`. Benenne die Programmdatei beim Packen in `nibu-launcher` um. Pflege die Photobox-Skripte und Daten separat unter `launcher/`. Für einen reinen Launcher-Test kann das Release in einem eigenen Ordner bleiben. Die Ordner `.qt/`, `CMakeFiles/` und andere CMake-Zwischendateien gehören zum Build. Das Icon aus `src/ico/` ist in der Programmdatei eingebettet.

Im Photobox-Ordner starten:

```bash
./start_launcher.sh
```

Das Skript verwendet seinen eigenen Ordner als Photobox-Wurzel. Aus einem separaten Testordner lässt sich eine bestehende Photobox explizit auswählen:

```bash
./start_launcher.sh --root /pfad/zur/photobox
```

Mit vollständig mitgelieferter Qt-Laufzeit braucht die Launcher-Oberfläche keine separate Qt-Installation. Fehlt das lokale Qt-Paket, startet das Skript mit den Qt-Bibliotheken des Zielsystems. Die vorhandenen Laufzeitpakete wurden aus Debian 13 erzeugt und benötigen **glibc 2.39 oder neuer**. Raspberry Pi OS Bookworm liegt unter dieser Mindestanforderung. AMD64 wurde lokal gestartet, ARM64 in der Emulation. Desktop-Tests auf den konkreten Mint-, Ubuntu- und Raspberry-Pi-Zielsystemen stehen noch aus.

Die Backend-Laufzeit gehört zum Photobox-Ordner. Sie braucht einen systemd-Benutzermanager, Bash, Caddy, die passende portable Python-Runtime mit den Abhängigkeiten der Photobox und die Linux-Camera-Bridge. Die Launcher-Skripte lesen und schreiben JSON über den integrierten Qt-CLI-Modus. Dafür sind weder eine grafische Sitzung noch System-`python3` oder `jq` erforderlich. Der optionale Kiosk-Autostart braucht `curl`. Die optionale Firewall-Integration setzt ein aktives UFW voraus.

## 2. Build und Bereitstellung

Zum Bauen werden CMake ab 3.21, C++17 und Qt 6 mit den Entwicklungspaketen für Widgets und Network benötigt. Die folgenden Befehle sind vom Repository-Hauptordner aus gedacht.

| Ziel | Build | Ausgabe |
| --- | --- | --- |
| AMD64 | `./LauncherLinux/build_amd.sh` | `LauncherLinux/artifacts/linux-amd64/nibu-launcher_amd` |
| ARM64 | `./LauncherLinux/build_arm.sh` | `LauncherLinux/artifacts/linux-arm64/nibu-launcher_arm` |

`build_amd.sh` läuft auf AMD64. `build_arm.sh` baut auf ARM64 nativ und verwendet auf AMD64 die Debian-Cross-Toolchain aus `debian-arm64.cmake`. Dafür werden ein AArch64-Cross-Compiler, ARM64-Qt-Entwicklungspakete und die Qt-Buildwerkzeuge für den Host gebraucht. Für ein natives ARM64-Release werden die ARM64-Qt-Pakete des Build-Rechners verwendet.

Bei fehlender oder veralteter Qt-Laufzeit führe vor dem Build `bundle_qt.sh amd` bzw. `bundle_qt.sh arm` im Ordner `LauncherLinux` aus. Das Skript liest standardmäßig `/usr/lib/x86_64-linux-gnu` bzw. `/usr/lib/aarch64-linux-gnu`. Ein abweichendes Bibliotheksverzeichnis kann als zweites Argument übergeben werden. Daraus erzeugt es die architekturspezifischen Verzeichnisse unter `LauncherLinux/lib/` und `LauncherLinux/plugins/`. Die Dateien sind lokale Build-Artefakte. Systemloader und Grafiktreiber stammen zur Laufzeit vom Zielsystem. Für ältere Linux-Systeme braucht das Release entsprechend kompatible Build- und Laufzeitpakete.

CMake installiert die Programmdatei, `start_launcher.sh` und das vorhandene Qt-Bundle der Zielarchitektur. Bei einem fehlenden Bundle gibt CMake eine Warnung aus. `bundle_qt.sh` ist ein Hilfsskript für den Build-Rechner. Der Build-Ordner selbst ist kein Release. Eine vorhandene CMake-Ausgabe kann auch mit `cmake --install <Build-Ordner> --prefix <Release-Ordner>` bereitgestellt werden.

## 3. Photobox einrichten

1. Die Weboberfläche unter `booth/`, das Caddyfile, die beiden Python-Server und die Linux-Camera-Bridge entsprechend der unten stehenden Pfade bereitstellen.
2. `./start_launcher.sh` als normaler Photobox-Benutzer aufrufen.
3. Im Tab **Erweitert** die Aktion **Alles installieren** wählen und die vier Ports bestätigen. Das Skript macht zuerst die Programme ausführbar (`chmod +x`): den Browser unter `Browser/`, Bridge, Camera-Worker und `gphoto2` unter `booth/tools/camerabridge/`, die portable Python-Runtime unter `python_linux_*/bin/` sowie `caddy` und `caddy_*` im Photobox-Hauptordner. Dafür sind keine Administratorrechte nötig. Danach prüft es die Laufzeitdateien, setzt die Dienstkonfiguration und installiert und startet den systemd-Watchdog.
4. Über **Starten** das Backend bei Bedarf manuell starten. In der Übersicht die vier Statusanzeigen prüfen und dann **Fotobox öffnen** wählen.
5. Bei Bedarf separat die Firewall-Freigabe oder eine Desktop- und Autostart-Verknüpfung einrichten.

Die Einrichtung schreibt Ports in die vorhandenen JSON-Dateien und bewahrt die übrigen Einstellungen. Ein vorhandener Rescue-Schlüssel bleibt erhalten. Bei fehlendem Schlüssel erzeugt die Einrichtung einen neuen. Die Kamera-Worker-Konfiguration kann dabei von einem Windows-Pfad auf den vorhandenen Linux-Worker umgestellt werden. Liegt nur ein Windows-Worker vor, wird dessen automatischer Start deaktiviert.

`src/watchdog/_health.txt` ist als Vorlage im Launcher eingebettet und wird bei Bedarf kopiert nach `booth/watchdog/_health.txt`. Eine vorhandene Datei wird beibehalten. Die Sprachdateien für Deutsch und Englisch liegen im Release unter `launcher/ui/`. Eigene Sprachdateien aus dem gewählten Photobox-Ordner haben Vorrang. Dort wird auch `launcher/ui/lang.txt` gespeichert. Die Dienstkonfiguration wird direkt in den unten genannten Dateien angelegt oder angepasst. Ein `defaultConfig/`-Ordner ist dafür entbehrlich.

### Deinstallation

**Alles deinstallieren** entfernt den systemd-Watchdog und stoppt das Backend. Die Photobox-Dateien, Einstellungen und Aufnahmen bleiben erhalten. Die Firewall-Freigabe und Desktop-Verknüpfungen werden separat entfernt. Die Dateien des Launcher-Releases können anschließend manuell entfernt werden.

## 4. Dienste, Ports und Konfiguration

| Dienst | Standardport | Konfiguration im Photobox-Ordner | Statusprüfung |
| --- | --- | --- | --- |
| Caddy | 8050 | `launcher/caddy_port.json`, Schlüssel `CADDY_PORT` | `http://127.0.0.1:8050/watchdog/_health.txt`, Antwort mit `OK` |
| Bridge API | 8052 | `booth/tools/camerabridge/APIServer/ApiServer_settings.json`, Schlüssel `Bridge.Port` | `http://127.0.0.1:8052/api/status`, HTTP 2xx |
| Python-Hauptserver | 8053 | `booth/tools/python_portable/server_config.json`, Schlüssel `Python_ServerPort` | `http://127.0.0.1:8050/pyapi/ping` über Caddy, JSON mit `"ok": true` |
| Python-Rescue-Server | 8054 | dieselbe `server_config.json`, Schlüssel `WatchdogPort` und `AuthKey` | `http://127.0.0.1:8054/ping`, JSON mit `"ok": true` |

Caddy benötigt `Caddy/Caddyfile` im Photobox-Ordner. Auf AMD64 sucht der Launcher dort zuerst nach einer ausführbaren `caddy_Amd`, dann nach `caddy_amd`. Auf ARM64 sucht er zuerst nach `caddy_arm`. Danach folgen `caddy` im Photobox-Hauptordner und `caddy` im `PATH`. Beide Architekturdateien können für Tests gemeinsam im Photobox-Hauptordner liegen. Caddy wird für das Photobox-Paket separat bereitgestellt.

`backend-control.sh` validiert das Caddyfile und übergibt `CADDY_PORT`, `BRIDGE_PORT` und `PY_PORT` als Umgebungsvariablen. Der Bridge-Standardpfad ist `booth/tools/camerabridge/APIServer/Photobox.Bridge.ApiServer`. Der optionale Linux-Worker liegt unter `booth/tools/camerabridge/Worker/CameraWorker`.

**Caddy-Port ändern** schreibt die Caddy-Einstellung und aktualisiert die lokalen HTTP-Ursprünge der Bridge. Danach das Backend neu starten. Ist eine Firewall-Freigabe eingerichtet, die Aktion **Firewall einrichten** erneut ausführen, um sie an den neuen Port anzupassen.

### Wie Python gestartet wird

Die Einstiegspunkte sind `booth/tools/python_portable/python_server.py` und `booth/tools/python_portable/watchdog_server.py`. Beide Prozesse arbeiten in diesem Verzeichnis. Der Ordnername `python_portable` bleibt für die bestehende Photobox-Struktur erhalten.

`backend-control.sh` wählt den Interpreter in dieser Reihenfolge:

1. Auf AMD64: `booth/tools/python_portable/python_linux_amd64/bin/python3`.
2. Auf ARM64: `booth/tools/python_portable/python_linux_arm64/bin/python3`.
3. Nur als Entwicklungs- oder Übergangslösung: `booth/tools/python_portable/.venv/bin/python`.
4. Nur als Entwicklungs- oder Übergangslösung: `python3` im Photobox-Hauptordner oder aus dem Systempfad.

Für ein Release muss die zur CPU passende portable Runtime zusammen mit `python_server.py`, `watchdog_server.py` und `requirements.txt` im Photobox-Ordner liegen. Die Vorabprüfung für den Backend-Start akzeptiert auch eine ausführbare `.venv/bin/python`, wenn kein System-`python3` verfügbar ist. Die Abhängigkeiten der Server werden innerhalb der portablen Runtime ausgeliefert.

Die beiden Runtime-Ordner dürfen bei der Erstellung getrennter AMD64- und ARM64-Releases jeweils auf die passende Zielarchitektur beschränkt werden.

Der Hauptserver erhält den Port als Kommandozeilenargument. Der Rescue-Server liest seinen Port und den Authentifizierungsschlüssel aus der JSON-Datei. Eine Windows-Datei `python.exe` ist für diesen Ablauf ohne Funktion.

## 5. systemd, Watchdog und Kiosk

**Starten**, **Stoppen** und **Neu starten** verwalten standardmäßig vier transiente systemd-Benutzerdienste. Ihre Namen enthalten eine Kennung des Photobox-Ordners und enden auf `-bridge.service`, `-python.service`, `-rescue.service` oder `-caddy.service`. Die Standardausgabe dieser Dienste landet in `logs/bridge.log`, `logs/python.log`, `logs/rescue.log` und `logs/caddy.log`.

Der Launcher-Watchdog ist ein eigener, persistenter Benutzerdienst `nibu-photobox-watchdog-<Kennung>.service`. Er verwendet die vier Healthchecks und kann bei einem Ausfall das Ensemble neu starten. Seine Ereignisse stehen in `logs/launcher_watchdog.log`. Er ist vom Python-Rescue-Dienst auf Port 8054 unabhängig.

- **Watchdog-Dienst installieren** richtet den Dienst für den aktuellen Benutzer ein, aktiviert und startet ihn.
- **Watchdog starten** aktiviert und startet einen bereits eingerichteten Dienst. **Watchdog stoppen** stoppt ihn und deaktiviert seinen automatischen Start.
- **Stoppen** in der Übersicht pausiert die automatische Wiederherstellung für zehn Minuten. **Neu starten** pausiert sie für zwei Minuten. Ein manueller **Start** hebt die Pause auf.
- Für einen Backend-Start beim Systemstart vor der Benutzeranmeldung lässt sich auf dem Zielgerät optional `loginctl enable-linger BENUTZER` einrichten. Der Kiosk-Browser braucht eine grafische Sitzung. [systemd loginctl](https://freedesktop.org/software/systemd/man/latest/loginctl.html)

**Fotobox öffnen** startet standardmäßig `Browser/fotobox-qtwebengine-host` aus dem Photobox-Ordner, sofern ausführbar. Sonst öffnet die Aktion die Caddy-URL im Standardbrowser. Die Desktop-Verknüpfung öffnet die Fotobox auf demselben Weg. Die separate Autostart-Verknüpfung startet nach der grafischen Anmeldung `kiosk_wait_and_start.sh`. Es wartet auf Caddy und die Python-API und öffnet den Qt-Browser im Kioskmodus.

## 6. Firewall

Die Firewall-Freigabe ist optional. Bei aktivem UFW kann der Launcher den eingehenden **Caddy-TCP-Port** freigeben. Die Aktion markiert ihre eigenen Regeln, lässt fremde Regeln bestehen und kann eigene alte Freigaben nach einem Portwechsel entfernen. UFW selbst wird durch den Launcher weder installiert noch aktiviert. [UFW-Handbuch](https://manpages.ubuntu.com/manpages/noble/man8/ufw.8.html)

Für Firewall-Aktionen im Launcher lässt sich pro Skript eine Rechteerhöhung aktivieren. Diese Einträge gehören in `launcher/launcher_config.ini` des Photobox-Ordners. Der Launcher öffnet dann ein Terminalfenster und führt das Skript dort mit `sudo` aus. Das Passwort wird im Terminal eingegeben. Er sucht nacheinander `x-terminal-emulator`, `gnome-terminal`, `konsole`, `xfce4-terminal`, `mate-terminal`, `lxterminal` und `xterm`. Wird keines gefunden, zeigt er den fertigen `sudo`-Befehl an, der sich im Terminal ausführen lässt. Privilegierte Aktionen sollten über vertrauenswürdige, administrativ verwaltete Skripte laufen.

```ini
[elevation]
firewall_install=true
firewall_uninstall=true
# check_firewall=true
```

Der laufende Firewall-Status erfordert ebenfalls Administratorrechte. Wer kein Terminalfenster beim Statusabruf möchte, kann den Check separat im Terminal ausführen:

```bash
sudo ./launcher/check_firewall.sh --root "$PWD"
```

## 7. Skripte und eigene Konfiguration

Die [Skriptübersicht](launcher_skript.md) beschreibt jede Datei aus `Skripte/` einzeln.

| Aktion | Mitgeliefertes Skript | Kommando oder Schnittstelle |
| --- | --- | --- |
| Einrichtung | `install.sh` | `--caddy PORT --bridge PORT --python PORT --watchdog PORT` |
| Deinstallation | `uninstall.sh` | Entfernt den Watchdog und stoppt das Backend. |
| Konfiguration prüfen | `check_install.sh` | Exit 0 für vollständig, Exit 1 für fehlende Dateien oder Einstellungen, höhere Codes für Fehler. |
| Caddy-Port bearbeiten | `edit_ports.sh` | `--caddy PORT` |
| Backend steuern | `backend-control.sh` | `start [--debug]`, `stop` oder `web` für einen reinen Caddy-Neustart. Die direkte Skriptaktion koordiniert keine Watchdog-Pause. |
| Watchdog steuern | `task_install.sh`, `task_start.sh`, `task_stop.sh`, `task_uninstall.sh`, `check_task.sh` | Die Logik liegt in `watchdog-task.sh`. Der Check liefert JSON mit `task_installed` oder `task_not_installed`. |
| Firewall steuern | `firewall_install.sh`, `firewall_uninstall.sh`, `check_firewall.sh` | Die Logik liegt in `firewall.sh`. Der Check liefert JSON mit `firewall_ok`, `firewall_rules_missing` oder `firewall_error`. |
| Fotobox und Kiosk öffnen | `open_app.sh`, `kiosk_wait_and_start.sh` | Die Desktop-Verknüpfungen werden vom Launcher erzeugt. |

Ein eigenes Aktionsskript unter `<Photobox>/launcher/` hat bei Aufrufen aus der Oberfläche Vorrang. Eigene `start.sh` und `stop.sh` ersetzen die entsprechenden Standardaktionen. Alternativ kann ein vorhandenes systemd-Target konfiguriert werden. Helferskripte im Terminal akzeptieren `--root PFAD` als erste Option. Normale Aufrufe aus dem Launcher erhalten `PHOTOBOX_ROOT` sowie den Photobox-Ordner als Arbeitsverzeichnis. Bei einem privilegierten Firewall-Aufruf übergibt der Launcher den Photobox-Pfad und den vollqualifizierten Launcherpfad als Argumente, damit die bereinigte Umgebung von `sudo` genügt.

Weitere Standardwerte und Optionen in `launcher/launcher_config.ini`:

```ini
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
program=Browser/fotobox-qtwebengine-host
```

`status_interval_ms` steuert die Aktualisierung der Oberfläche. Der Hintergrund-Watchdog prüft separat mit einem Intervall von fünf Sekunden und begrenzt Wiederholungsversuche nach einem Neustart.

## 8. Fehler prüfen

| Beobachtung | Prüfung |
| --- | --- |
| `Launcher fehlt` | `nibu-launcher` muss ausführbar sein und neben `start_launcher.sh` liegen. |
| Falsche Architektur | `dpkg --print-architecture` mit der Release-Architektur vergleichen. |
| Fehlendes Qt, QPA-Fehler oder `GLIBC_… not found` | Start über `start_launcher.sh` prüfen. `lib/<Architektur>/` und `plugins/<Architektur>/platforms/` müssen zum Build passen. Ein GLIBC-Fehler erfordert einen kompatiblen Build oder eine neuere Systembasis. |
| GUI startet, Backend bleibt offline | Die Vorabprüfung und die Konsole in der Übersicht kontrollieren. Für Caddy, Python und Bridge die Dienstlogs unter `logs/` lesen. |
| Benutzer-systemd ist nicht erreichbar | In der Sitzung des Photobox-Benutzers mit `systemctl --user status` prüfen. |
| Watchdog startet das Backend unerwartet erneut | `logs/launcher_watchdog.log` prüfen. Für einen dauerhaften Wartungsstopp zuerst im Tab **Erweitert** den Watchdog stoppen. |
| Python-Importfehler | `logs/python.log` prüfen und die benötigten Module in genau der verwendeten Python-Umgebung installieren. |
| Kiosk startet zu früh oder gar nicht | Caddy-Healthcheck und Python-Ping über Caddy prüfen. Der Kiosk-Autostart setzt eine grafische Anmeldung voraus. |
