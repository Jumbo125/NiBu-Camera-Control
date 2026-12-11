#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
options=()

case "$(uname -m)" in
  aarch64|arm64)
    build_dir="$script_dir/build/arm64"
    ;;
  x86_64|amd64)
    build_dir="$script_dir/build/arm64-cross"
    options+=("-DCMAKE_TOOLCHAIN_FILE=$script_dir/debian-arm64.cmake")
    ;;
  *)
    echo "Für den ARM64-Build wird ein ARM64- oder AMD64-Linux-System benötigt." >&2
    exit 2
    ;;
esac

cmake -S "$script_dir" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release "${options[@]}"
cmake --build "$build_dir" --parallel
cmake --install "$build_dir" --prefix "$script_dir/artifacts/linux-arm64"
