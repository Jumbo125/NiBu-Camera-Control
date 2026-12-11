# spec.md — WorkerLinux (libgphoto2-CameraWorker)

## Scope

`WorkerLinux` liefert einen zu `Worker/Photobox.CameraBridge` IPC-kompatiblen
CameraWorker für Linux (`linux-x64`, `linux-arm64`, inkl. Raspberry Pi OS
64-Bit), auf Basis von `libgphoto2` (CLI-Tool `gphoto2`, da keine gepflegte
.NET-Bindung existiert). Er implementiert `IBridgeWorker` aus
`Worker/Photobox.Bridge.WorkerIpc` vollständig und spricht mit dem bereits
Linux-fähigen `APIServer` über dasselbe längenpräfixierte UTF-8-JSON-Named-
Pipe-Protokoll wie der Windows-Worker.

Der vollständige Implementierungsplan inkl. Referenzverhalten des
Windows-Worker, gphoto2-Mapping-Tabelle und Dateiliste steht in
[plan.md](plan.md). Dieses Dokument ist die verbindliche Kurzfassung des
Vertrags; bei Abweichungen gilt der Code in `Worker/Photobox.Bridge.Shared`
und `Worker/Photobox.Bridge.WorkerIpc` als Quelle der Wahrheit (nur lesend
referenziert, siehe [AGENTS.md](AGENTS.md)).

## Architektur

```
APIServer  --Named Pipe (PhotoboxBridge.Cmd)-->  WorkerLinux (gphoto2-CLI)  -->  Kamera
```

Ersetzt ausschließlich die Kamera-Backend-Schicht des Windows-Worker
(Canon EDSDK, Nikon `CameraControl.Devices`, WIA/`PortableDeviceLib`) durch
`gphoto2`-Prozessaufrufe. Der IPC-Vertrag, alle DTO-Feldnamen, Commands und
Fehlercodes bleiben unverändert.

## Supported release targets

| Target | Script | Output |
|---|---|---|
| AMD64 / Intel 64-bit | `build_amd.sh` | `artifacts/linux-x64/CameraWorker` |
| ARM64 / 64-bit Raspberry Pi OS | `build_arm.sh` | `artifacts/linux-arm64/CameraWorker` |

Beide Skripte publishen `Release`, self-contained, single-file,
nicht-getrimmt. Sie benötigen eine Linux- oder WSL-Umgebung mit .NET 8 SDK.
Konfigurationsdateien (`appsettings.json`) bleiben bewusst extern neben der
Executable.

## Compatibility requirements

- `IBridgeWorker`, Command-Namen, DTO-JSON-Feldnamen und Fehlercodes aus
  `Photobox.Bridge.Shared`/`Photobox.Bridge.WorkerIpc` bleiben unverändert
  (siehe [plan.md](plan.md), Abschnitt 1).
- `WorkerLinux` enthält eine eigene, net8.0-native Kopie von
  `BridgeIpcServer`/`IBridgeWorker`/`IpcJson` (fachlich identisch zu
  `Worker/Photobox.Bridge.WorkerIpc`, aber unabhängig gepflegt, da
  `APIServer` und Worker immer paarweise auf demselben OS laufen und es
  daher keinen Laufzeitgrund gibt, die bestehende `net48`-Bibliothek
  anzufassen). Nur `Photobox.Bridge.Shared` (DTOs/Commands/ErrorCodes) wird
  unverändert per `ProjectReference` aus `Worker/` eingebunden.
- Pipe-Name muss mit dem im `APIServer` konfigurierten `Bridge.PipeName`
  übereinstimmen (Default `Photobox.CameraBridge.CommandPipe` im
  APIServer-Beispiel bzw. `PhotoboxBridge.Cmd` als Shared-Default). Legacy-
  Präfix `\\.\pipe\` wird akzeptiert und auf den reinen Namen normalisiert.
- Capture-Pfade aus `CaptureRequestDto.Path`/`FileName` werden unverändert
  behandelt (lokale Linux-Pfade oder gemountete Netzwerkfreigaben) — keine
  Windows-Pfadumschreibung.
- Relative lokale Pfade (z. B. `defaultCaptureFolder`) werden relativ zu
  `AppContext.BaseDirectory` aufgelöst.
- Nicht unterstützte Fähigkeiten (z. B. eine Kameraeinstellung, die das
  konkrete Modell nicht bietet, oder LiveView ohne `--capture-movie`-Support)
  liefern einen stabilen Fehlercode statt stillschweigendem Erfolg.

## Explicit external limitation

- **Kein harter USB-Bus-Reset im Prozess.** Das Windows-Pendant
  (`TargetedUsbReset`, WMI + `cfgmgr32`) hat keine sichere, allgemeine
  Linux-Entsprechung ohne hartcodierte Geräte-IDs. Ein echter Reset muss über
  udev-Regeln/systemd bzw. die Betriebsumgebung erfolgen; der Worker
  protokolliert diese Einschränkung statt sie zu simulieren.
- **Konkrete Kamera-/Treiber-Unterstützung ist hier nicht verifizierbar**
  (keine Hardware, keine Linux-Laufzeitumgebung in dieser Entwicklungsumgebung
  verfügbar). Vor Produktivbetrieb mit der tatsächlichen Canon-/Nikon-Kamera
  `gphoto2 --auto-detect` und `gphoto2 --list-config` auf dem Zielgerät
  prüfen — insbesondere für sehr neue Modelle (z. B. Nikon Z8) kann die
  `libgphoto2`-Unterstützung lückenhaft sein. Produktiv im Einsatz ist u. a.
  die **Nikon D3300** (eigener Treiber im Windows-Worker,
  `Worker/CameraControl.Devices/Nikon/NikonD3300.cs`) — laut libgphoto2-
  Kameraliste als etabliertes Modell gelistet, LiveView-Umfang vor Ort zu
  prüfen; diese Einzelmodell-Prüfung ist aber nachrangig gegenüber der
  generischen Breitenkompatibilität (siehe [plan.md](plan.md), Abschnitt 5),
  die alle von libgphoto2 unterstützten Hersteller (u. a. Canon, Nikon, Sony,
  Fujifilm, Olympus/OM System, Panasonic, Pentax) gleichermaßen über die
  config-generische Implementierung abdecken soll, statt auf ein Modell
  zugeschnitten zu sein.
- Der `camera-map.json`-Mechanismus des Windows-Worker (Modell→Treiber-
  Override) hat unter `gphoto2` keine Entsprechung, da libgphoto2 Kameras
  selbst über eigene Camlibs erkennt.
