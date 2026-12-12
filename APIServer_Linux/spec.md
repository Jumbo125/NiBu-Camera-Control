# Linux port specification

## Scope

`Photobox.Bridge.ApiServer` is a .NET 8 headless HTTP server. It exposes the existing
CameraBridge HTTP API and communicates with a local worker through the existing
length-prefixed UTF-8 JSON named-pipe protocol. `Photobox.Bridge.Shared` remains
`netstandard2.0`; `Photobox.Bridge.WorkerIpc` targets both `net48` and `net8.0`.

## Supported release targets

| Target | Script | Output |
| --- | --- | --- |
| AMD64 / Intel 64-bit | `build_amd.sh` | `artifacts/linux-x64/Photobox.Bridge.ApiServer` |
| ARM64 / 64-bit Raspberry Pi OS | `build_arm.sh` | `artifacts/linux-arm64/Photobox.Bridge.ApiServer` |

Both scripts publish `Release`, self-contained, single-file, non-trimmed executables.
They require a Linux or WSL environment with the .NET 8 SDK. The JSON configuration is
kept external by design and must accompany the executable.

## Compatibility requirements

- Keep the public HTTP routes, JSON field names, IPC commands, and existing configuration
  property names unchanged.
- Accept a legacy `\\.\pipe\` pipe-name prefix, but use the normalized pipe name for the
  portable .NET named-pipe implementation.
- Resolve `Worker.ExePath` relative to the executable directory when it is not absolute.
  Do not reinterpret capture paths received through the HTTP API; they belong to the
  worker and may refer to mounted network storage.
- Retain `--one-instance`, `--one_instance`, and `--on-instance`. The process is headless;
  Windows tray and console-window behavior are intentionally unavailable on Linux.

## Explicit external limitation

This source tree does not contain the camera worker, a camera SDK, or camera drivers.
Therefore only the API server and IPC library can be made Linux-portable here. A Linux
worker must be supplied separately and use a camera SDK/driver supported on the selected
architecture. The former Windows PnP/WMI USB reset is not performed on Linux; the API
server logs that limitation and leaves recovery to the worker or the host OS.
