# Prompt: API-Server auf Linux portieren

```text
PROJEKTPFAD = <PFAD_ZUM_APISERVER>

Lies zuerst diese Dateien vollständig:
- <PROJEKTPFAD>/spec.md
- <PROJEKTPFAD>/README.md
- <PROJEKTPFAD>/AGENTS.md, falls vorhanden

Analysiere keine bin- und obj-Ordner.

Untersuche anschließend den gesamten C#-Quellcode und bewerte, ob das Projekt
unter Linux auf AMD64/Intel 64 Bit und ARM64 (Raspberry Pi mit 64-Bit-OS) laufen
kann.

Schreibe das Projekt für Linux um, soweit dies innerhalb dieses Projekts möglich
ist:

- Entferne oder ersetze Windows-spezifische Annahmen, Pfade, `.exe`-Namen,
  Windows Forms, Tray-UI, WMI, Windows-PnP-Reset, COM, Registry und Windows-APIs.
- Erhalte die bestehende HTTP-API, das öffentliche CLI-Verhalten, die JSON-DTOs,
  die Fehlercodes und die IPC-Schnittstelle, sofern technisch möglich.
- Betreibe den API-Server unter Linux als headless Dienst. Legacy-Optionen für
  Tray oder Windows-Konsolenfenster dürfen kompatibel akzeptiert werden, haben
  unter Linux aber keine GUI-Wirkung.
- Behandle lokale Worker-Pfade korrekt: absolute Pfade, relative Pfade relativ zu
  `AppContext.BaseDirectory` und lokale `file://`-URIs. Lehne nichtlokale Worker-
  URIs klar ab. Capture-Pfade dürfen nicht umgeschrieben werden, weil sie vom
  Worker interpretiert werden und auf gemountete Netzwerkpfade zeigen können.
- Behalte die lokale Named-Pipe-Kommunikation bei. Akzeptiere das Legacy-Präfix
  `\\.\pipe\`, verwende intern aber den normalisierten Pipe-Namen.
- Der Pipe-Name muss mit dem Linux-Worker übereinstimmen, beispielsweise
  `Photobox.CameraBridge.CommandPipe`.
- Ergänze die nötigen RuntimeIdentifiers `linux-x64` und `linux-arm64` in der
  `.csproj`, falls sinnvoll.
- Die Worker-IPC-Bibliothek soll für einen Linux-Worker auch ein `net8.0`-Target
  besitzen, ohne die bestehende `net48`-Kompatibilität unnötig zu entfernen.
- Behalte einen API-seitigen USB-Reset nicht als Windows-P/Invoke bei. Wenn keine
  sichere, allgemeine Linux-Lösung im Projekt möglich ist, verwende einen klaren
  protokollierten No-op und dokumentiere die Einschränkung.

Dokumentiere deutlich, dass die eigentliche Kamera-Ansteuerung nicht Teil dieses
Projekts ist und der Worker wegen der Canon-/Nikon-/DigiCam-Windows-Implementierung
separat auf `libgphoto2` portiert werden muss.

Build-Ausgabe:

- Lege `build_arm.sh` für `linux-arm64` und `build_amd.sh` für `linux-x64` an.
- Beide Skripte sollen self-contained Single-File-Releases unter
  `artifacts/linux-arm64` bzw. `artifacts/linux-x64` erzeugen.
- Konfigurationsdateien dürfen für den Betrieb extern neben dem Single-File-
  Executable bleiben.
- Verwende Linux-kompatible LF-Zeilenenden in den `.sh`-Dateien.
- Aktualisiere README.md, spec.md und AGENTS.md passend zur Linux-Nutzung.

Wichtig:
- Nicht bauen, nicht publishen und keine Tests ausführen.
- Keine Dateien außerhalb von <PROJEKTPFAD> ändern.
- Falls eine Linux-Portierung wegen externer Windows-Komponenten, Kamera-SDKs,
  Treibern, Named Pipes, COM, Registry oder ähnlichem nicht vollständig möglich
  ist, ändere nur den sicher portierbaren Teil und dokumentiere die konkrete
  Einschränkung deutlich.
- Prüfe zum Abschluss nur statisch die Änderungen, zum Beispiel auf
  Leerzeichenfehler, JSON, Shell-Zeilenenden, widersprüchliche Dokumentation und
  verbleibende Windows-spezifische Verweise.

Gib am Ende kurz an:
1. welche Dateien geändert oder neu angelegt wurden,
2. ob AMD64 und ARM64 via WSL gebaut werden können,
3. welche Einschränkungen für Linux bleiben.
```
