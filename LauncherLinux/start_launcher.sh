#!/bin/bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
if command -v dpkg >/dev/null; then
    architecture=$(dpkg --print-architecture)
else
    architecture=$(uname -m)
    [[ $(getconf LONG_BIT) == 64 ]] || architecture=32-bit
fi
case "$architecture" in
    x86_64|amd64) runtime=amd ;;
    aarch64|arm64) runtime=arm ;;
    *)
        printf 'Nicht unterstützte Architektur: %s. Erwartet wird AMD64 oder ARM64.\n' "$architecture" >&2
        exit 2
        ;;
esac

if [[ ! -x $root/nibu-launcher ]]; then
    printf 'Launcher fehlt: %s/nibu-launcher\n' "$root" >&2
    exit 1
fi

export NIBU_LAUNCHER_ENTRY="$root/start_launcher.sh"
if [[ -f $root/lib/$runtime/libQt6Core.so.6 ]]; then
    if [[ ${1:-} != --config && ! -d $root/plugins/$runtime/platforms ]]; then
        printf 'Qt-Plattformplugins fehlen unter %s/plugins/%s/platforms.\n' "$root" "$runtime" >&2
        exit 1
    fi
    export NIBU_ORIGINAL_LD_LIBRARY_PATH=${LD_LIBRARY_PATH-}
    export NIBU_ORIGINAL_QT_PLUGIN_PATH=${QT_PLUGIN_PATH-}
    export NIBU_QT_PLUGIN_DIR="$root/plugins/$runtime"
    export LD_LIBRARY_PATH="$root/lib/$runtime${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
    export QT_PLUGIN_PATH="$NIBU_QT_PLUGIN_DIR"
fi

exec "$root/nibu-launcher" "$@"
