#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"
port=$(configuration caddy_port)

for ((attempt=0; attempt<60; attempt++)); do
    if curl --noproxy '*' -fsS --max-time 1 "http://127.0.0.1:$port/watchdog/_health.txt" >/dev/null 2>&1 &&
       curl --noproxy '*' -fsS --max-time 1 "http://127.0.0.1:$port/pyapi/ping" >/dev/null 2>&1; then
        exec bash "$script_dir/open_app.sh" --kiosk
    fi
    sleep 1
done
echo "Fotobox-Webserver ist noch nicht erreichbar." >&2
exit 1
