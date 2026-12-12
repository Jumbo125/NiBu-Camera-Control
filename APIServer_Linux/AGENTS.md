# Contributor notes

- Treat `Photobox.Bridge.ApiServer` as a headless, cross-platform .NET 8 service.
  Do not add Windows Forms, WMI, Registry, COM, P/Invoke, or `.exe` path assumptions.
- Preserve the HTTP API, shared DTO field names, and IPC command names. Normalize legacy
  Windows pipe notation only at the configuration boundary.
- Keep `Worker.ExePath` local and resolve relative paths from `AppContext.BaseDirectory`.
  Forward capture paths unchanged to the worker.
- `bin`, `obj`, and `artifacts` are generated output and must not be analysed or committed.
- Keep `build_arm.sh` and `build_amd.sh` POSIX shell scripts with LF line endings. They
  publish self-contained single-file releases for their stated runtime identifiers.
- The camera worker and camera SDK are external to this repository. Do not claim that
  camera capture works on Linux until a Linux-capable worker has been deployed.
