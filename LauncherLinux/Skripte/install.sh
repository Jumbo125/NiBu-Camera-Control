#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"

configuration preflight
configuration install "$@"
bash "$script_dir/watchdog-task.sh" task_install
