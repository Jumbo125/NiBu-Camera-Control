# spec.md — Photobox.CameraBridge.Gphoto2 (Implementierungsdetails)

Verbindlicher Vertrag/Architekturentscheidungen: [../spec.md](../spec.md) und
[../plan.md](../plan.md). Diese Datei ergänzt nur die konkreten technischen
Details dieser Implementierung (Config-Namen, Prozessaufrufe, Konstanten).

## gphoto2-Config-Property-Namen (`Core/GphotoCameraHost.cs`)

| DTO-Feld | gphoto2 `--get-config`/`--set-config`-Name | Fallback |
|---|---|---|
| `iso` | `iso` | — |
| `shutter` | `shutterspeed` | — |
| `whiteBalance` | `whitebalance` | — |
| `aperture` | `aperture` | `f-number` (falls `aperture` keinen `Current`-Wert liefert) |
| `exposure` | `exposurecompensation` | — |

Diese Namen entsprechen der PTP-Config-Namensgebung, wie sie die meisten
libgphoto2-Camlibs (Canon EOS, Nikon, Sony, Fujifilm PTP-Treiber) verwenden.
Modelle mit abweichenden Namen werden über den generischen
`GetConfigAsync`/Choice-Mechanismus abgefragt — liefert eine Kamera eine
Property unter einem anderen Namen nicht, bleibt das entsprechende DTO-Feld
`null` (kein stiller Fehler, aber auch kein Crash).

## Prozessaufrufe (`Core/GphotoCli.cs`)

Alle Aufrufe ausschließlich über `ProcessStartInfo` + `ArgumentList`:

- `gphoto2 --auto-detect` — Geräteliste (Modell + Port).
- `gphoto2 --port <port> --summary` — Seriennummer-Parsing (Freitext-Suche
  nach `Serial Number:`), Fallback Port-String.
- `gphoto2 --port <port> --get-config <name>` — `Current:`/`Choice: N <wert>`
  parsen.
- `gphoto2 --port <port> --set-config a=1 --set-config b=2 ...` — mehrere
  Werte in einem Aufruf.
- `gphoto2 --port <port> --capture-image-and-download --filename <pfad> --force-overwrite`
- `gphoto2 --port <port> --capture-movie --stdout` — langlebiger Prozess,
  stdout als Binärstrom (SOI/EOI-Split in `GphotoLiveViewPump.ExtractFrames`).
- `gphoto2 --port <port> --capture-preview --filename -` — Fallback,
  Einzelaufruf pro Frame, stdout = ein JPEG.

## Busy-Erkennung (`GphotoCli.LooksLikeBusy`)

Exit-Code ≠ 0 und `stderr` enthält eines von: `Could not claim the usb
device`, `Device busy`, `is busy`, `-53`, `PTP I/O error`, `Lock`. Bei Treffer
greift exponentielles Retry (`GphotoCameraHost.RetryBusyAsync`: bis 8
Versuche, Start 200 ms, Verdopplung bis max. 2000 ms) — fachliches Äquivalent
zu `CameraHost.RetryBusyAsync` im Windows-Original (dort 120 ms/8
Versuche bzw. 300 ms/6 Versuche für Nikon).

## LiveView-Zustandsmaschine (`GphotoLiveViewPump`)

1. Primär `--capture-movie --stdout`. Kommt binnen 5 s (`MovieStartupGrace`)
   kein einziges Frame, wird dauerhaft auf den Preview-Poll-Fallback
   umgeschaltet (pro `Start()`-Lebenszyklus, nicht pro Prozess-Restart).
2. Im Movie-Modus: >2 s ohne Frame → Stream-Prozess killen und neu starten.
3. `StuckAfterFailures = 5` aufeinanderfolgende Fehlversuche (nur bei
   fehlendem Fortschritt, NICHT pro `Start()`-Aufruf zurückgesetzt — wie im
   Windows-Original) → `Stuck`-Event → `GphotoUsbWatchdog` übernimmt.
4. Fallback-Poll-Modus: ein `--capture-preview`-Aufruf pro Frameperiode
   (`TargetFps`-abhängig), Timeout 10 s pro Aufruf.

## Circuit Breaker (`GphotoUsbWatchdog`)

1:1 nach [`CAMERA_RECOVERY_CIRCUIT_BREAKER.md`](../../CAMERA_RECOVERY_CIRCUIT_BREAKER.md)
(DEV-Root), mit einer Abweichung: "hard reconnect" bedeutet hier
ausschließlich erneutes `gphoto2 --auto-detect` (kein gezielter PnP-/USB-Reset
im Prozess möglich, siehe README.md "Bekannte Einschränkungen"). Alle
Zeitkonstanten (Cooldown 10 min, LockedFault-Auto-Retry 45 min,
Restart-Breadcrumb-TTL 1 h, RealSuccessWaitTimeout 6 s) sind identisch zum
Windows-Original übernommen.

## Pfadauflösung

- `DefaultCaptureFolder` relativ zu `AppContext.BaseDirectory`
  (`AppSettingsLoader.ResolveCaptureFolder`).
- `CaptureRequestDto.Path`/`FileName` unverändert behandelt — absolute
  Linux-Pfade (`Path.IsPathRooted`) bleiben wie angegeben, relative Pfade
  werden unter `DefaultCaptureFolder` aufgehängt. Keine Windows-Pfad-
  Umschreibung.
