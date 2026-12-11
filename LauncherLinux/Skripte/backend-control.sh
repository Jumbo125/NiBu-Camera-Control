#!/bin/bash
set -Eeuo pipefail

source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"
root=$PHOTOBOX_ROOT
hash=$(printf '%s' "$root" | sha256sum)
prefix="nibu-photobox-${hash:0:16}"
python_dir="$root/booth/tools/python_portable"
api_dir="$root/booth/tools/camerabridge/APIServer"
started=()

unit_name() {
    printf '%s-%s.service' "$prefix" "$1"
}

stop_units() {
    local service unit status result=0
    for service in "$@"; do
        unit=$(unit_name "$service")
        if status=$(systemctl --user show --property=LoadState --value "$unit"); then
            if [[ $status != not-found ]]; then
                systemctl --user stop "$unit" || result=1
            fi
        else
            result=1
        fi
    done
    return "$result"
}

start_service() {
    local name=$1 dir=$2 unit
    shift 2
    unit=$(unit_name "$name")
    if systemctl --user is-active --quiet "$unit"; then
        printf '%s läuft bereits.\n' "$unit"
        return
    fi
    local output="append:$root/logs/$name.log"
    started=("$name" "${started[@]}")
    if [[ ${NIBU_DEBUG:-} == true ]]; then
        printf 'Starte %s in %s\n' "$unit" "$dir"
    fi
    systemd-run --user --quiet --collect --service-type=exec --unit="$unit" \
        --working-directory="$dir" --setenv="CADDY_PORT=${CADDY_PORT:?}" \
        --setenv="BRIDGE_PORT=$BRIDGE_PORT" --setenv="PY_PORT=$PY_PORT" \
        --setenv=PYTHONUNBUFFERED=1 --property=Restart=on-failure --property=RestartSec=2s \
        --property="StandardOutput=$output" \
        --property="StandardError=$output" -- "$@"
    printf '%s gestartet. Log: %s\n' "$unit" "$root/logs/$name.log"
}

program() {
    if [[ -x $root/$1 ]]; then
        printf '%s' "$root/$1"
    else
        command -v "$1"
    fi
}

case "${1:-}" in
    start|web)
        ports=$(configuration read)
        read -r CADDY_PORT BRIDGE_PORT PY_PORT watchdog_port <<< "$ports"
        export CADDY_PORT BRIDGE_PORT PY_PORT
        caddy=$(program caddy)
        mkdir -p -- "$root/logs"
        trap 'if (("${#started[@]}")); then stop_units "${started[@]}" || true; fi' ERR
        (cd -- "$root" && "$caddy" validate --config "$root/Caddy/Caddyfile" --adapter caddyfile)
        if [[ ${2:-} == --debug ]]; then
            export NIBU_DEBUG=true
        fi
        if [[ $1 == web ]]; then
            stop_units caddy
            start_service caddy "$root" "$caddy" run --config "$root/Caddy/Caddyfile" --adapter caddyfile
            exit 0
        fi
        if [[ -x $python_dir/.venv/bin/python ]]; then
            python="$python_dir/.venv/bin/python"
        else
            python=$(program python3)
        fi
        api=${NIBU_API_BINARY:-$api_dir/Photobox.Bridge.ApiServer}
        api_dir=$(dirname -- "$api")
        if [[ ! -x $api ]]; then
            printf 'Bridge API fehlt oder ist nicht ausführbar: %s\n' "$api" >&2
            exit 1
        fi
        start_service bridge "$api_dir" "$api"
        start_service python "$python_dir" "$python" "$python_dir/python_server.py" "$PY_PORT"
        start_service rescue "$python_dir" "$python" "$python_dir/watchdog_server.py"
        start_service caddy "$root" "$caddy" run --config "$root/Caddy/Caddyfile" --adapter caddyfile
        ;;
    stop)
        stop_units caddy rescue python bridge
        ;;
    *)
        exit 2
        ;;
esac
