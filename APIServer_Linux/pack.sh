#!/usr/bin/env bash
# Packt veröffentlichte API-Server-Builds als tar.gz mit Symlinks und Ausführrechten.
# Aufruf: ./pack.sh [--arm64|--amd64|--all] [Zieldatei]
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
output_dir="$script_dir/artifacts"

case "${1-}" in
  --arm64) builds=(linux-arm64); shift ;;
  --amd64) builds=(linux-x64); shift ;;
  --all) builds=(linux-x64 linux-arm64); shift ;;
  -h|--help)
    printf 'Aufruf: %s [--arm64|--amd64|--all] [Zieldatei]\nStandard: --arm64\n' "$0"
    exit 0
    ;;
  *) builds=(linux-arm64) ;;
esac

if (( $# > 1 )) || [[ ${1-} == -* ]]; then
  printf 'Aufruf: %s [--arm64|--amd64|--all] [Zieldatei]\n' "$0" >&2
  exit 2
fi

suffix=${builds[0]}
if (( ${#builds[@]} > 1 )); then suffix=linux; fi
archive=${1:-"$output_dir/apiserver-$suffix.tar.gz"}

for build in "${builds[@]}"; do
  if [[ ! -x "$output_dir/$build/Photobox.Bridge.ApiServer" ]]; then
    build_script=build_arm.sh
    if [[ $build == linux-x64 ]]; then build_script=build_amd.sh; fi
    printf 'Build fehlt oder ist nicht ausführbar: artifacts/%s (zuerst bash %s ausführen)\n' "$build" "$build_script" >&2
    exit 1
  fi
done

compressor=gzip
if command -v pigz >/dev/null; then compressor=pigz; fi

temporary_archive="$(mktemp -- "$output_dir/.apiserver-pack.XXXXXX")"
trap 'rm -f -- "$temporary_archive"' EXIT
tar -C "$output_dir" -cf - "${builds[@]}" | "$compressor" -1 > "$temporary_archive"
mv -fT -- "$temporary_archive" "$archive"

printf 'Fertig: %s (%s)\n' "$archive" "$(du -h -- "$archive" | cut -f1)"
