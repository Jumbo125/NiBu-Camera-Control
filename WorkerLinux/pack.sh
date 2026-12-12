#!/usr/bin/env bash
# Packt beide Builds in ein tar.gz (erhält Symlinks und Ausführrechte beim Kopieren über Windows).
# Aufruf: ./pack.sh [Zieldatei]
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
archive=${1:-"$script_dir/artifacts/worker-linux.tar.gz"}

for arch in linux-x64 linux-arm64; do
  if [[ ! -f $script_dir/artifacts/$arch/CameraWorker ]]; then
    printf 'Build fehlt: artifacts/%s (zuerst build_amd.sh / build_arm.sh ausführen)\n' "$arch" >&2
    exit 1
  fi
  for bundle in gphoto2 v4l-utils; do
    [[ -d $script_dir/artifacts/$arch/$bundle ]] ||
      printf 'Warnung: artifacts/%s/%s fehlt und ist nicht im Archiv.\n' "$arch" "$bundle" >&2
  done
done

# Schnellste Kompression; pigz nutzt alle Kerne, falls installiert.
compressor=gzip
if command -v pigz >/dev/null; then compressor=pigz; fi

tar -C "$script_dir/artifacts" -cf - linux-x64 linux-arm64 | "$compressor" -1 > "$archive"

printf 'Fertig: %s (%s)\n' "$archive" "$(du -h -- "$archive" | cut -f1)"
