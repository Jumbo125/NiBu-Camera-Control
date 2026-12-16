#!/bin/sh
set -eu

output_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
cd "$output_dir/.."

set -- \
    CameraBridgeCli/artifacts \
    Browser/Browser_Linux/artifacts \
    APIServer_Linux/artifacts \
    WorkerLinux/artifacts \
    caddy_amd \
    caddy_arm

for source in "$@"; do
    if [ ! -e "$source" ]; then
        printf 'Fehlender Pfad: %s/%s\n' "$PWD" "$source" >&2
        exit 1
    fi
done

if ! command -v zip >/dev/null 2>&1; then
    printf 'Bitte zuerst zip installieren.\n' >&2
    exit 1
fi

archive="$output_dir/full_linux_apps.zip"
temp_dir=$(mktemp -d "$output_dir/.package-linux.XXXXXX")
trap 'rm -rf -- "$temp_dir"' EXIT
trap 'exit 1' HUP INT TERM

zip -q -r -y -MM "$temp_dir/full_linux_apps.zip" "$@"
mv -fT -- "$temp_dir/full_linux_apps.zip" "$archive"
printf 'ZIP erstellt: %s\n' "$archive"
