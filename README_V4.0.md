# NiBu Photobox – V4.0 Änderungsübersicht

Stand: 30. November 2026  
Umfang: Änderungen am Launcher und am Fotobox-Browser vom 29. und 30. November 2026.

## Launcher

### Umstellung von PHP auf Python/Caddy

Der Launcher verwendet jetzt das Python-/Caddy-Modell mit Rescue-Watchdog.

- PHP wird nicht mehr vorausgesetzt oder geprüft: kein `php-cgi.exe`, keine `php.ini`, kein Port `8051` und keine `caddy_php_port.json`.
- Der Caddy-Port wird aus `launcher/caddy_port.json` (`CADDY_PORT`) gelesen; ohne Datei gilt Port `8050`.
- Der Bridge-API-Port wird weiterhin aus `ApiServer_settings.json` gelesen.
- Python-Hauptserver-Port, Watchdog-/Rescue-Port und die Prüfung des `AuthKey` stammen aus `server_config.json`.
- Vor einem Start prüft ein neuer Preflight-Check, ob Caddy, Python, `python_server.py`, `watchdog_server.py` und eine gültige `server_config.json` vorhanden sind.

### Neue Überwachung und Healthchecks

Die Statusanzeige überwacht jetzt Caddy, Bridge API, Python und den Py-Rescue-/Watchdog-Dienst.

- Caddy: `http://127.0.0.1:8050/watchdog/_health.txt`
- Python über Caddy: `http://127.0.0.1:8050/pyapi/ping`
- Py-Rescue/Watchdog direkt: `http://127.0.0.1:8054/ping`

Die Ports können je nach Installation abweichen; maßgeblich sind die oben genannten Konfigurationsdateien.

### Verbesserte Launcher-Oberfläche

- Die Portbearbeitung ist auf den Caddy-Port ausgerichtet; PHP-Portfelder wurden entfernt.
- Die Statusanzeige wertet strukturierte JSON-Statuscodes für Firewall und Aufgabenplanung aus.
- Fehlende Firewall-Regeln werden mit den betroffenen Namen und Ports angezeigt.
- Für den Taskplaner gibt es eindeutige Rückmeldungen, ob die Aufgabe installiert ist oder erst installiert werden muss.
- Die Hinweise zum Kiosk-Autostart und der Link zum Windows-Autostart-Ordner bleiben verfügbar.

### Bessere Ausgaben bei Skripten

- Logeinträge verwenden klare Kennzeichnungen: `[OK]`, `[FAIL]`, `[RUN]` und `[TIMEOUT]`.
- Fehlende Skriptdateien, abgebrochene UAC-Abfragen und Zeitüberschreitungen werden verständlich gemeldet.
- Bei Prüfskripten mit `allOk=false` wird dies als Fehler erkannt und nicht fälschlich als Erfolg angezeigt.

## Fotobox-Browser

### Druckereinstellungen aus der Webseite öffnen

Der Kiosk-Browser stellt jetzt eine neue JavaScript-Funktion bereit:

```js
window.hostApp.printerProperties();
```

Beispiel für einen Button in der Fotobox-Webseite:

```html
<button type="button" onclick="window.hostApp?.printerProperties()">
  Druckereinstellungen
</button>
```

Die Funktion steht nur innerhalb des NiBu-Photobox-Browsers zur Verfügung, nicht in einem normalen Browser wie Chrome oder Firefox.

### Verhalten unter Windows

- Öffnet direkt das native Eigenschaftsfenster des eingerichteten Standarddruckers.
- Das Fenster ist dem Kioskfenster zugeordnet und erscheint modal davor.
- Ist kein gültiger Standarddrucker vorhanden oder kann dessen Treiberfenster nicht geöffnet werden, zeigt der Browser eine verständliche Fehlermeldung.

### Verhalten unter Linux

- Öffnet den nativen Qt-/CUPS-Druckdialog mit dem Standarddrucker vorausgewählt.
- Die verfügbaren Druckoptionen kommen vom installierten CUPS-Druckertreiber.
- Der Dialog ist modal mit dem Kioskfenster verbunden; nach dem Schließen wird das Kioskfenster wieder aktiviert.
- Für den Linux-Browser wird zusätzlich das Qt-Modul `PrintSupport` benötigt.

## CameraBridgeCli

Für Skripte, PHP und Python steht zusätzlich `CameraBridgeCli.exe` zur Verfügung. Das Tool
kommuniziert per HTTP mit dem ApiServer; die Kamera und die Geräteauswahl werden weiterhin
vom Worker gesteuert.

```powershell
CameraBridgeCli.exe worker_status
CameraBridgeCli.exe worker_show_devices
CameraBridgeCli.exe worker_select_device_serial "ABC123"
CameraBridgeCli.exe worker_start
CameraBridgeCli.exe worker_restart
```

Die Worker-Befehle geben bei Erfolg JSON auf `stdout` aus. Fehler werden als JSON auf
`stderr` ausgegeben und zusätzlich über einen Exit-Code signalisiert. Die Auswahl per
Seriennummer ist stabiler als die Auswahl über eine numerische Geräte-ID. Die vollständige
Befehlsreferenz befindet sich in [`CameraBridgeCli/README.md`](CameraBridgeCli/README.md).

## Technische Hinweise

- Die Windows-Druckerfunktion nutzt das native Windows-Druckertreiberfenster; es wird kein Druckauftrag ausgelöst.
- Die Linux-Variante hängt von einer funktionierenden CUPS-/Qt-Druckereinrichtung ab.
- Der Browser behält seine bisherigen Kioskfunktionen: minimieren, Kiosk aktivieren/deaktivieren, wiederherstellen und schließen.

## Betroffene Komponenten

| Bereich | Wichtige Dateien |
|---|---|
| Launcher | `Launcher/src/NiBuLauncher/AdvancedForm.cs`, `Services/ConfigReader.cs`, `Services/PreflightChecker.cs`, `Services/StatusChecker.cs`, `Services/Watchdog.cs`, `Services/ScriptRunner.cs` |
| CameraBridgeCli | `CameraBridgeCli/Program.cs`, `CameraBridgeCli/Commands.cs`, `CameraBridgeCli/README.md` |
| Windows-Browser | `browser/MainForm.cs` |
| Linux-Browser | `browser/Browser_Linux/src/mainwindow.cpp`, `hostbridge.*`, `CMakeLists.txt` |
