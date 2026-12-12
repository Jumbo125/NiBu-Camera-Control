#!/usr/bin/env bash
# Baut die Qt-Oberfläche und legt die Konfiguration mit den Qt-Pfaden daneben ab.
# QT_LIB_DIR / QT_PLUGIN_DIR überschreiben die Pfade (relativ zum Worker-Ordner).
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
case "${1:-}" in
  amd64) runtime=amd ;;
  arm64) runtime=arm ;;
  *) printf 'Aufruf: %s {amd64|arm64} Ausgabeordner\n' "$0" >&2; exit 2 ;;
esac
output=${2:?Ausgabeordner fehlt}

toolchain=()
if [[ $1 == arm64 && $(uname -m) != aarch64 ]]; then
  toolchain=(-DCMAKE_TOOLCHAIN_FILE="$script_dir/../LauncherLinux/debian-arm64.cmake")
fi

build_dir="$script_dir/ui/build/$1"
cmake -S "$script_dir/ui" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release "${toolchain[@]}"
cmake --build "$build_dir" --parallel
cmake --install "$build_dir" --prefix "$output"

cat > "$output/camera-ui.json" <<JSON
{
  "qtLibDir": "${QT_LIB_DIR:-../../../../launcher/lib/$runtime}",
  "qtPluginDir": "${QT_PLUGIN_DIR:-../../../../launcher/plugins/$runtime}"
}
JSON
