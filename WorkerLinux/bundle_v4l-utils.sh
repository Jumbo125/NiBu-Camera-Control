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
stage=$(mktemp -d "$output/.v4l-utils.XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
mkdir -p "$stage/debs/partial" "$stage/root" "$stage/bundle"/{bin,lib,licenses}
touch "$stage/status"

# Paketauflösung unabhängig von den Paketen des Build-Rechners.
apt-get --download-only --yes --no-install-recommends \
  -o Debug::NoLocking=1 \
  -o APT::Architecture="$architecture" \
  -o Dir::State::status="$stage/status" \
  -o Dir::Cache::archives="$stage/debs" \
  install "v4l-utils:$architecture"

for archive in "$stage"/debs/*.deb; do
  package=$(dpkg-deb -f "$archive" Package)
  if [[ $package != libc6 ]]; then
    dpkg-deb -x "$archive" "$stage/root"
  fi
done

bundle="$stage/bundle"
install -m 755 "$stage/root/usr/bin/v4l2-ctl" "$bundle/bin/v4l2-ctl"
if [[ -d $stage/root/lib/$triplet ]]; then
  cp -a -- "$stage/root/lib/$triplet"/. "$bundle/lib/"
fi
cp -a -- "$stage/root/usr/lib/$triplet"/. "$bundle/lib/"

for copyright in "$stage"/root/usr/share/doc/*/copyright; do
  [[ -f $copyright ]] || continue
  package_dir=${copyright%/copyright}
  install -m 644 "$copyright" "$bundle/licenses/${package_dir##*/}.txt"
done

previous="$stage/previous"
if [[ -e $output/v4l-utils ]]; then
  mv -T -- "$output/v4l-utils" "$previous"
fi
if ! mv -T -- "$bundle" "$output/v4l-utils"; then
  if [[ -d $previous ]]; then
    mv -T -- "$previous" "$output/v4l-utils"
  fi
  exit 1
fi
printf 'v4l-utils bereit: %s/v4l-utils\n' "$output"
