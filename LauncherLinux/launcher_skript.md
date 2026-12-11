# Skripte des Linux-Launchers

Die Quelldateien liegen unter [Skripte/](Skripte/). Kopiere den Inhalt von `Skripte/` einmalig nach `launcher/` neben der Launcher-Programmdatei. Danach kannst du die Dateien dort direkt pflegen. Öffentliche Skripte mit `--root` erwarten diese Option vor den übrigen Argumenten. Im Release verwenden sie standardmäßig den übergeordneten Photobox-Ordner.

## Einrichtung und Backend

| Skript | Aufgabe und Aufruf |
| --- | --- |
| [install.sh](Skripte/install.sh) | Prüft die Laufzeitdateien, schreibt die Portkonfiguration, legt bei Bedarf den Healthcheck an und richtet den Watchdog ein. Erwartet `--caddy PORT`. `--bridge PORT`, `--python PORT` und `--watchdog PORT` sind optional. |
| [uninstall.sh](Skripte/uninstall.sh) | Entfernt den Watchdog und stoppt das Backend. Konfigurationen, Aufnahmen und Firewall-Regeln bleiben erhalten. |
| [check_install.sh](Skripte/check_install.sh) | Prüft Laufzeitdateien, Ports, Rescue-Schlüssel und Healthcheck-Datei. Exit 0 bedeutet vollständig, Exit 1 unvollständig, Exit 2 einen Konfigurationsfehler. |
| [edit_ports.sh](Skripte/edit_ports.sh) | Schreibt mit `--caddy PORT` den neuen Caddy-Port und aktualisiert die lokalen HTTP-Ursprünge der Bridge. |
| [backend-control.sh](Skripte/backend-control.sh) | Steuert Caddy, Bridge, Python und Rescue als systemd-Benutzerdienste. Befehle sind `start [--debug]`, `stop` und `web` für einen Caddy-Neustart. |
| [common.sh](Skripte/common.sh) | Gemeinsamer Helfer für den Photobox-Pfad, das Launcher-Startskript und den Aufruf des Qt-CLI-Modus. Wird von anderen Skripten eingebunden. |

Bei `start` und `web` sucht `backend-control.sh` im Photobox-Hauptordner auf AMD64 zuerst nach `caddy_Amd`, dann nach `caddy_amd`. Auf ARM64 sucht es zuerst nach `caddy_arm`. Fehlt eine passende ausführbare Datei, folgen `caddy` im Photobox-Hauptordner und `caddy` im `PATH`. Das Caddyfile liegt relativ zum gewählten Photobox-Ordner unter `Caddy/Caddyfile`.

## Konfiguration ohne grafische Sitzung

Die Shell-Skripte verwenden QtCore für JSON und speichern jede geänderte Datei atomar. Der direkte Aufruf funktioniert auch aus einem separaten Release-Ordner.

```bash
./start_launcher.sh --config --root /pfad/zur/photobox read
./launcher/edit_ports.sh --root /pfad/zur/photobox --caddy 8150
```

| CLI-Aktion | Argumente und Ausgabe |
| --- | --- |
| `install` | `--caddy PORT` sowie optional `--bridge PORT`, `--python PORT` und `--watchdog PORT`. Schreibt die Grundkonfiguration und meldet die gespeicherten Ports. |
| `edit_ports` | `--caddy PORT`. Aktualisiert den Caddy-Port und die lokalen HTTP-Ursprünge der Bridge und meldet die gespeicherten Ports. |
| `read` | Vier durch Leerzeichen getrennte Ports in der Reihenfolge Caddy, Bridge, Python, Rescue. |
| `caddy_port` | Gibt nur den Caddy-Port aus. |
| `preflight` | Prüft die Laufzeitdateien. |
| `check_install` | Prüft zusätzlich die gespeicherte Grundkonfiguration. |

Exitcode 0 steht für Erfolg, 1 für eine unvollständige Prüfung und 2 für einen Aufruf- oder Konfigurationsfehler. `install.sh` übernimmt zusätzlich die Einrichtung des systemd-Watchdogs.

## Watchdog

| Skript | Aufgabe |
| --- | --- |
| [task_install.sh](Skripte/task_install.sh) | Erstellt die systemd-Benutzer-Unit für den Watchdog, aktiviert und startet sie. |
| [task_start.sh](Skripte/task_start.sh) | Aktiviert und startet den bereits eingerichteten Watchdog. |
| [task_stop.sh](Skripte/task_stop.sh) | Stoppt den Watchdog und deaktiviert dessen automatischen Start. |
| [task_uninstall.sh](Skripte/task_uninstall.sh) | Stoppt und deaktiviert den Watchdog und entfernt seine Unit-Datei. |
| [check_task.sh](Skripte/check_task.sh) | Gibt den Installationsstatus und bei vorhandener Unit den Aktivitätsstatus als JSON aus. |
| [watchdog-task.sh](Skripte/watchdog-task.sh) | Enthält die gemeinsame systemd-Logik hinter den fünf Watchdog-Aufrufen. |

## Firewall

Die Firewall-Aktionen benötigen ein aktives UFW und Administratorrechte.

| Skript | Aufgabe |
| --- | --- |
| [firewall_install.sh](Skripte/firewall_install.sh) | Gibt den Caddy-TCP-Port frei und kann alte, vom Launcher markierte Freigaben nach einem Portwechsel entfernen. |
| [firewall_uninstall.sh](Skripte/firewall_uninstall.sh) | Entfernt die vom Launcher markierten UFW-Regeln dieses Photobox-Ordners. |
| [check_firewall.sh](Skripte/check_firewall.sh) | Prüft die Freigabe für den konfigurierten Caddy-Port und gibt den Status als JSON aus. |
| [firewall.sh](Skripte/firewall.sh) | Gemeinsame Implementierung. Die drei öffentlichen Firewall-Skripte sind Verweise auf diese Datei. |

## Fotobox und Kiosk

| Skript | Aufgabe |
| --- | --- |
| [open_app.sh](Skripte/open_app.sh) | Öffnet die Fotobox über den Launcher. Optional kann `--kiosk` übergeben werden. |
| [kiosk_wait_and_start.sh](Skripte/kiosk_wait_and_start.sh) | Wartet auf Caddy und die Python-API. Sobald beide antworten, öffnet es die Fotobox im Kioskmodus. |

Build, Release und Betrieb sind in der [Launcher-Anleitung](readme_launcher_linux.md) beschrieben.
