# AGENTS.md — Photobox.CameraBridge.Gphoto2

Übergeordnete, verbindliche Regeln: [../AGENTS.md](../AGENTS.md) (insbesondere:
`Worker/` niemals verändern, nur `Photobox.Bridge.Shared` per
`ProjectReference` referenzieren). Diese Datei ergänzt nur projektlokale
Konventionen für Arbeit innerhalb dieses Unterordners.

## Konventionen in diesem Projekt

- `gphoto2` ausschließlich über `Core/GphotoCli.cs` aufrufen (nie direkt
  `ProcessStartInfo` in anderen Dateien duplizieren) — zentraler Ort für
  `ProcessStartInfo`+`ArgumentList`, Busy-Erkennung und Logging der Aufrufe.
- Neue Kamera-Settings/Fähigkeiten: zuerst in `GphotoCameraHost` als
  generische `--get-config`/`--set-config`-Property behandeln, nicht als
  herstellerspezifischer Sonderfall (siehe [../plan.md](../plan.md)
  Abschnitt 5 "Breitenkompatibilität").
- Der IPC-Vertrag (`Ipc/`) ist eine bewusst eigenständige Kopie, kein Verweis
  auf `Worker/Photobox.Bridge.WorkerIpc` (siehe [../plan.md](../plan.md)
  Abschnitt 0 für die Begründung). Änderungen hier NICHT in `Worker/`
  nachziehen und umgekehrt.
- Bei Verhaltensfragen zum Windows-Original: [../plan.md](../plan.md)
  Abschnitt 2 ("Referenzverhalten des Windows-Worker") zuerst konsultieren,
  erst danach im Windows-Code selbst suchen (nur lesend).
- Code-Kommentare sparsam und auf Deutsch, nur wenn ein WARUM nicht aus dem
  Code selbst hervorgeht.

## Build/Test

```bash
dotnet build Photobox.CameraBridge.Gphoto2.csproj   # nur zur lokalen Prüfung
../build_amd.sh
../build_arm.sh
```

Während einer Portierungs-/Erweiterungsaufgabe laut
`Worker/Convert_toLinux_Worker.md`: **nicht bauen, nicht publishen, keine
Tests ausführen** — nur statisch prüfen (siehe `../workbook.md` für den
aktuellen Stand der letzten statischen Prüfung).
