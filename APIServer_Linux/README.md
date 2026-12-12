# Photobox CameraBridge API Server on Linux

This repository contains the HTTP API server, shared protocol DTOs, and the IPC server
library used by a camera worker. The API server targets `.NET 8` and is portable to
`linux-x64` (AMD64/Intel 64-bit) and `linux-arm64` (including a 64-bit Raspberry Pi OS).

## Build

Run the matching script from a Linux shell or WSL:

```bash
./build_amd.sh   # linux-x64
./build_arm.sh   # linux-arm64
```

Each script creates a self-contained, single-file executable at
`artifacts/linux-x64/Photobox.Bridge.ApiServer` or
`artifacts/linux-arm64/Photobox.Bridge.ApiServer`. `ApiServer_settings.json` deliberately
remains next to the executable because it is deployment-specific configuration.

## Run and configuration

Copy and edit `Photobox.Bridge.ApiServer/ApiServer_settings.json` beside the published
executable, then run it from that directory. The process handles normal Linux service
signals through the .NET host. The legacy `--headless`, `--tray`, and `--window_console`
arguments are accepted by the command-line configuration layer but have no GUI effect on
Linux; the server always runs headlessly.

`Worker.ExePath` is optional. It may be an absolute path, a path relative to the API
server directory, or a `file://` URI. Only a locally executable worker can be started by
the API server; an `http://`, `smb://`, or other remote URI is rejected explicitly. A
network share mounted by Linux is a normal local path and is supported. Capture request
paths (`path` and `fileName`) are forwarded unchanged through IPC, so the worker remains
the authority for local, mounted, or remote camera-storage paths.

The checked-in settings disable worker autostart because no camera worker executable is
included here. Configure a Linux-capable worker and enable autostart only after setting
`Worker.ExePath`.

## Compatibility and limitations

The HTTP routes, JSON DTOs, named-pipe protocol, configuration property names, and
single-instance options are retained. The IPC library now targets both `net48` and
`net8.0`, so a Linux worker can use the `net8.0` target.

No camera worker, vendor camera SDK, or Linux camera driver is present in this project.
Consequently, a published API server starts on Linux, but camera selection, capture, and
live view require an externally supplied Linux worker that implements `IBridgeWorker` and
can access the camera. The previous Windows WMI/Configuration Manager USB reset has no
safe generic Linux equivalent and is now a logged no-op; implement hardware recovery in
the worker or through the host's device-management configuration.
