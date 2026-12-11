#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

case "$(uname -m)" in
  x86_64|amd64) ;;
  *)
    echo "Für den AMD64-Build wird ein AMD64-Linux-System benötigt." >&2
    exit 2
    ;;
esac

build_dir="$script_dir/build/amd64"
cmake -S "$script_dir" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release
cmake --build "$build_dir" --parallel
cmake --install "$build_dir" --prefix "$script_dir/artifacts/linux-amd64"
