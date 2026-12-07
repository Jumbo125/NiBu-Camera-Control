# AGENTS.md

Anweisungen für KI-Agenten (Claude Code etc.), die in diesem Repository arbeiten.

## Scope — wichtigste Regel

Dieses Repo ist **ausschließlich** das CLI-Tool `CameraBridgeCli`. Es ruft den bestehenden
Photobox CameraBridge ApiServer per HTTP auf.

- **Niemals** Dateien unter `C:\Users\AndreasRottmann\Desktop\photo-software\DEV\APIServer`
  verändern. Dieses Projekt ist nur Referenz (lesend), um die HTTP-API korrekt anzusprechen.
- Keine Kamera-/Worker-Logik hier neu implementieren oder duplizieren — das übernimmt der
  ApiServer bzw. der dahinterliegende Worker-Prozess vollständig.
- Die verbindliche Quelle für "welcher CLI-Befehl ruft welchen Endpunkt auf" ist
  [spec.md](spec.md). Bei Unklarheiten dort zuerst nachsehen, bevor im ApiServer-Code gesucht
  wird.

## Architektur in einem Satz

`CameraBridgeCli.exe <command>` → ein HTTP-Request an den ApiServer (`/api/...`) → Antwort wird
1:1 (bzw. leicht formatiert) auf stdout ausgegeben, Fehler auf stderr mit passendem Exit Code.

## Projektprinzipien

- **Minimal halten.** Kein Dependency-Overhead, keine Abstraktionsschichten für Dinge, die es
  nur einmal gibt. Ein Befehl = ein HTTP-Call = eine Funktion.
- Kein eigener Zustand, keine Konfigurationsdatei nötig — Verbindungsdaten kommen über
  CLI-Flags/Env-Vars (siehe README.md).
- Neue Befehle nur hinzufügen, wenn sie einem tatsächlich vorhandenen ApiServer-Endpunkt
  entsprechen (siehe `BridgeApiEndpointMappings.cs` im ApiServer-Projekt als Referenz, nur
  lesend). Erst spec.md erweitern, dann implementieren.
- Code-Kommentare sparsam und auf Deutsch, nur wenn ein WARUM nicht aus dem Code selbst
  hervorgeht (passend zum Stil im ApiServer-Projekt).

## Build/Test

```powershell
dotnet build
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Vor jedem Commit: `dotnet build` muss ohne Warnings/Errors durchlaufen.

## Wenn sich die ApiServer-API ändert

1. Betroffene Endpunkte/DTOs im ApiServer-Projekt (nur lesen) prüfen.
2. Mapping-Tabelle in spec.md aktualisieren.
3. Erst danach den CLI-Code anpassen.
