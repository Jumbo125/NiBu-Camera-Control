#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"
exec bash "$script_dir/watchdog-task.sh" "$(basename -- "$0" .sh)"
