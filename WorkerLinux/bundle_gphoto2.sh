#!/usr/bin/env bash
set -euo pipefail

case "${1:-}" in
  amd64) triplet=x86_64-linux-gnu ;;
  arm64) triplet=aarch64-linux-gnu ;;
  *) printf 'Aufruf: %s {amd64|arm64} Ausgabeordner\n' "$0" >&2; exit 2 ;;
esac
architecture=$1
output=${2:?Ausgabeordner fehlt}

mkdir -p -- "$output"
output=$(cd -- "$output" && pwd -P)
stage=$(mktemp -d "$output/.gphoto2.XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
mkdir -p "$stage/debs/partial" "$stage/root" "$stage/bundle"/{bin,lib,camlibs,iolibs,licenses}
touch "$stage/status"

# Paketauflösung unabhängig von den Paketen des Build-Rechners.
apt-get --download-only --yes --no-install-recommends \
  -o Debug::NoLocking=1 \
  -o APT::Architecture="$architecture" \
  -o Dir::State::status="$stage/status" \
  -o Dir::Cache::archives="$stage/debs" \
  install "gphoto2:$architecture"

for archive in "$stage"/debs/*.deb; do
  package=$(dpkg-deb -f "$archive" Package)
  if [[ $package != libc6 ]]; then
    dpkg-deb -x "$archive" "$stage/root"
  fi
done

libraries="$stage/root/usr/lib/$triplet"
bundle="$stage/bundle"
install -m 755 "$stage/root/usr/bin/gphoto2" "$bundle/bin/gphoto2"
if [[ -d $stage/root/lib/$triplet ]]; then
  cp -a -- "$stage/root/lib/$triplet"/. "$bundle/lib/"
fi
cp -a -- "$libraries"/. "$bundle/lib/"
cp -a -- "$libraries"/libgphoto2/*/. "$bundle/camlibs/"
cp -a -- "$libraries"/libgphoto2_port/*/. "$bundle/iolibs/"
rm -r -- "$bundle/lib/libgphoto2" "$bundle/lib/libgphoto2_port"

for copyright in "$stage"/root/usr/share/doc/*/copyright; do
  [[ -f $copyright ]] || continue
  package_dir=${copyright%/copyright}
  install -m 644 "$copyright" "$bundle/licenses/${package_dir##*/}.txt"
done

previous="$stage/previous"
if [[ -e $output/gphoto2 ]]; then
  mv -T -- "$output/gphoto2" "$previous"
fi
if ! mv -T -- "$bundle" "$output/gphoto2"; then
  if [[ -d $previous ]]; then
    mv -T -- "$previous" "$output/gphoto2"
  fi
  exit 1
fi
printf 'gphoto2 bereit: %s/gphoto2\n' "$output"
