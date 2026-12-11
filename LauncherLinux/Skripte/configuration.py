#!/usr/bin/env python3
"""Read or update the configuration used by the Linux launcher."""
import argparse
import json
import os
import secrets
import sys
import tempfile
from pathlib import Path
from urllib.parse import urlsplit, urlunsplit


def load(path, default=None):
    if default is not None and not path.exists():
        return default
    value = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(value, dict):
        raise ValueError(f"{path}: JSON-Objekt erwartet")
    return value


def port(value):
    if isinstance(value, bool) or not str(value).isascii() or not str(value).isdecimal():
        raise ValueError("Port muss eine ganze Zahl sein")
    number = int(value)
    if not 1 <= number <= 65535:
        raise ValueError("Port muss zwischen 1 und 65535 liegen")
    return number


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent, delete=False) as file:
        temporary = Path(file.name)
        try:
            json.dump(value, file, ensure_ascii=False, indent=2)
            file.write("\n")
            file.close()
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


class Configuration:
    def __init__(self, root):
        self.root = root
        self.health_path = root / "booth/watchdog/_health.txt"
        self.caddy_path = root / "launcher/caddy_port.json"
        self.python_path = root / "booth/tools/python_portable/server_config.json"
        binary = os.environ.get(
            "NIBU_API_BINARY", "booth/tools/camerabridge/APIServer/Photobox.Bridge.ApiServer"
        )
        self.api_binary = root / binary
        self.api_path = self.api_binary.parent / "ApiServer_settings.json"

    def documents(self):
        return load(self.caddy_path, {}), load(self.api_path, {}), load(self.python_path, {})

    @staticmethod
    def ports(caddy, api, python):
        bridge = api.get("Bridge", {})
        return (
            port(caddy.get("CADDY_PORT", caddy.get("caddy_port", caddy.get("caddyPort", 8050)))),
            port(bridge.get("Port", api.get("Bridge.Port", api.get("Port", 8052)))),
            port(python.get("Python_ServerPort", python.get("ServerPort", python.get("port", 8053)))),
            port(python.get("WatchdogPort", 8054)),
        )

    @staticmethod
    def update_origins(bridge, previous, current):
        origins = []
        for origin in bridge.get("AllowedOrigins") or []:
            url = urlsplit(origin)
            if url.scheme == "http" and url.hostname in ("localhost", "127.0.0.1") and url.port == previous:
                origin = urlunsplit(url._replace(netloc=f"{url.hostname}:{current}"))
            origins.append(origin)
        origins.extend(f"http://{host}:{current}" for host in ("127.0.0.1", "localhost"))
        bridge["AllowedOrigins"] = list(dict.fromkeys(origins))

    def configure(self, args):
        caddy, api, python = self.documents()
        previous, bridge_port, python_port, watchdog = self.ports(caddy, api, python)
        bridge_port = args.bridge if args.action == "install" else bridge_port
        python_port = args.python if args.action == "install" else python_port
        watchdog = args.watchdog if args.action == "install" else watchdog
        if len({args.caddy, bridge_port, python_port, watchdog}) != 4:
            raise ValueError("Die vier Dienste benötigen unterschiedliche Ports")

        if args.action == "install":
            self.install_health_file()

        caddy["CADDY_PORT"] = args.caddy
        bridge = api.setdefault("Bridge", {})
        self.update_origins(bridge, previous, args.caddy)
        if args.action == "install":
            bridge.update(Port=bridge_port, BindAddress="127.0.0.1")
            bridge.setdefault("PipeName", "Photobox.CameraBridge.CommandPipe")
            python.update(port=bridge_port, Python_ServerPort=python_port, WatchdogPort=watchdog)
            webroot = python.get("caddyWebroot", "")
            if not webroot or "\\" in webroot or "__BASE_DIR__" in webroot or ":" in webroot:
                python["caddyWebroot"] = str(self.root / "booth")
            if not str(python.get("AuthKey") or "").strip():
                python["AuthKey"] = secrets.token_urlsafe(32)
            server = api.get("Server")
            if isinstance(server, dict) and str(server.get("ExePath", "")).lower().endswith(".exe"):
                server.update(ExePath=str(self.api_binary), camerabridge_server_headless=True)
            logging = api.get("Logging")
            if isinstance(logging, dict) and "\\" in str(logging.get("LogFile", "")):
                logging["LogFile"] = str(self.root / "logs/ApiServer_log.txt")
            worker = api.setdefault("Worker", {})
            old_worker = str(worker.get("ExePath", ""))
            linux_worker = self.root / "booth/tools/camerabridge/Worker/CameraWorker"
            if old_worker.lower().endswith(".exe") or not old_worker and os.access(linux_worker, os.X_OK):
                available = os.access(linux_worker, os.X_OK)
                worker.update(
                    ExePath=str(linux_worker) if available else "",
                    Args="--one-instance" if available else "",
                    AutoStartOnBoot=available, AutoStartWhenUnreachable=available,
                )
                if "\\" in str(worker.get("LogFile", "")):
                    worker.pop("LogFile", None)
                if not available:
                    print("Linux-Worker fehlt. Der Windows-Worker-Autostart wurde deaktiviert.")
            save(self.python_path, python)
        if api and (self.api_path.exists() or args.action == "install"):
            save(self.api_path, api)
        save(self.caddy_path, caddy)
        print(f"Ports gespeichert: Caddy={args.caddy}, Bridge={bridge_port}, Python={python_port}, Rescue={watchdog}")

    def install_health_file(self):
        if self.health_path.is_file():
            return
        template = Path(__file__).parent / "watchdog/_health.txt"
        content = template.read_bytes()
        self.health_path.parent.mkdir(parents=True, exist_ok=True)
        try:
            with self.health_path.open("xb") as file:
                file.write(content)
        except FileExistsError:
            if not self.health_path.is_file():
                raise

    def check(self, runtime_only):
        files = [self.api_binary, self.root / "Caddy/Caddyfile",
                 self.python_path.parent / "python_server.py", self.python_path.parent / "watchdog_server.py"]
        if not runtime_only:
            files.extend([self.caddy_path, self.api_path, self.python_path, self.health_path])
        missing = [str(path) for path in files if not path.is_file()]
        if self.api_binary.is_file() and not os.access(self.api_binary, os.X_OK):
            missing.append(f"{self.api_binary} (Ausführungsrecht fehlt)")
        if not runtime_only and not missing:
            caddy, api, python = self.documents()
            if len(set(self.ports(caddy, api, python))) != 4:
                missing.append("Die Dienstports müssen unterschiedlich sein")
            if not str(python.get("AuthKey") or "").strip():
                missing.append("AuthKey fehlt in server_config.json")
        if missing:
            print("Fehlt: " + ", ".join(missing))
            return 1
        print("Photobox-Laufzeitdateien vorhanden" if runtime_only else "Grundkonfiguration vorhanden")
        return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    sub = parser.add_subparsers(dest="action", required=True)
    for name in ("install", "edit_ports"):
        command = sub.add_parser(name)
        command.add_argument("--caddy", required=True, type=port)
        if name == "install":
            for key, default in (("bridge", 8052), ("python", 8053), ("watchdog", 8054)):
                command.add_argument("--" + key, type=port, default=default)
    sub.add_parser("read")
    sub.add_parser("caddy_port")
    sub.add_parser("preflight")
    sub.add_parser("check_install")
    args = parser.parse_args()
    config = Configuration(args.root.resolve(strict=True))
    if args.action in {"install", "edit_ports"}:
        config.configure(args)
    elif args.action == "caddy_port":
        caddy = load(config.caddy_path, {})
        print(config.ports(caddy, {}, {})[0])
    elif args.action == "read":
        print(*config.ports(*config.documents()))
    else:
        return config.check(args.action == "preflight")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, TypeError, AttributeError) as error:
        print(f"Konfigurationsfehler: {error}", file=sys.stderr)
        sys.exit(2)
