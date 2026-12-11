#!/bin/bash

script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
if [[ ${1:-} == --root ]]; then
    PHOTOBOX_ROOT=${2:?Pfad nach --root erforderlich}
    shift 2
fi
PHOTOBOX_ROOT=$(cd -- "${PHOTOBOX_ROOT:-$script_dir/..}" && pwd -P)
if [[ -z ${NIBU_LAUNCHER:-} ]]; then
    if [[ -x $script_dir/../start_launcher.sh ]]; then
        NIBU_LAUNCHER="$script_dir/../start_launcher.sh"
    else
        NIBU_LAUNCHER="$script_dir/../nibu-launcher"
    fi
fi
export PHOTOBOX_ROOT NIBU_LAUNCHER

configuration() {
    python3 "$script_dir/configuration.py" --root "$PHOTOBOX_ROOT" "$@"
}
