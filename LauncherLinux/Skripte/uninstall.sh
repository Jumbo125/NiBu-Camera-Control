#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"

# Disable automatic recovery before stopping the backend.
bash "$script_dir/watchdog-task.sh" task_uninstall
if [[ -f $PHOTOBOX_ROOT/launcher/stop.sh ]]; then
    bash "$PHOTOBOX_ROOT/launcher/stop.sh"
elif [[ -n ${NIBU_BACKEND_TARGET:-} ]]; then
    systemctl --user stop -- "$NIBU_BACKEND_TARGET"
else
    bash "$script_dir/backend-control.sh" stop
fi
echo "Backend und Watchdog gestoppt. Konfigurationen und Aufnahmen bleiben erhalten."
