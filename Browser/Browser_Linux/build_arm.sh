#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

case "$(uname -m)" in
  aarch64|arm64)
    exec "$script_dir/build.sh" arm64
    ;;
  x86_64|amd64)
    ;;
  *)
    echo "Use an AMD64 or ARM64 Linux build host." >&2
    exit 2
    ;;
esac

if ! command -v aarch64-linux-gnu-g++ >/dev/null ||
   [[ ! -f /usr/lib/aarch64-linux-gnu/cmake/Qt6WebEngineWidgets/Qt6WebEngineWidgetsConfig.cmake ||
      ! -f /usr/lib/x86_64-linux-gnu/cmake/Qt6HostInfo/Qt6HostInfoConfig.cmake ]]; then
  echo "Install the AArch64 cross compiler, ARM64 Qt development packages and AMD64 Qt build tools. See README.md." >&2
  exit 1
fi

build_dir="$script_dir/build/arm64-cross"
output_dir="$script_dir/artifacts/linux-arm64"

cmake -S "$script_dir" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$script_dir/debian-arm64.cmake"
cmake --build "$build_dir" --parallel
cmake --install "$build_dir" --prefix "$output_dir"
