#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

case "${1:-$(uname -m)}" in
  arm|arm64|aarch64) target=arm64 ;;
  amd|amd64|x86_64) target=amd64 ;;
  *)
    echo "Usage: $0 [arm64|amd64]" >&2
    exit 2
    ;;
esac

case "$(uname -m)" in
  aarch64|arm64) host=arm64 ;;
  x86_64|amd64) host=amd64 ;;
  *) host=unsupported ;;
esac

if [[ "$target" != "$host" ]]; then
  echo "Run the $target build in a $target Linux environment with Qt 6 development packages." >&2
  exit 2
fi

build_dir="$script_dir/build/$target"
output_dir="$script_dir/artifacts/linux-$target"

cmake -S "$script_dir" -B "$build_dir" -DCMAKE_BUILD_TYPE=Release
cmake --build "$build_dir" --parallel
cmake --install "$build_dir" --prefix "$output_dir"
