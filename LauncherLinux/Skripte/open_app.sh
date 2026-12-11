#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"
exec "$NIBU_LAUNCHER" --root "$PHOTOBOX_ROOT" --open-app "$@"
