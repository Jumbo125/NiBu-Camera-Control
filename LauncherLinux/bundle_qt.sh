#!/bin/bash
set -euo pipefail
shopt -s nullglob

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
case "${1:-}" in
    amd) triplet=x86_64-linux-gnu ;;
    arm) triplet=aarch64-linux-gnu ;;
    *) printf 'Aufruf: %s {amd|arm} [Bibliotheksordner]\n' "$0" >&2; exit 2 ;;
esac
runtime=$1
source_dir=${2:-/usr/lib/$triplet}
source_plugins="$source_dir/qt6/plugins"

if [[ ! -f $source_dir/libQt6Widgets.so.6 || ! -f $source_plugins/platforms/libqxcb.so ]]; then
    printf 'Qt-Laufzeit für %s fehlt unter %s.\n' "$runtime" "$source_dir" >&2
    exit 1
fi

stage=$(mktemp -d "$root/.qt-bundle.XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
mkdir -p -- "$stage/lib" "$stage/plugins"
declare -A copied=()
declare -A copyrights=()
queue=(libQt6Widgets.so.6 libQt6Network.so.6)
add_dependencies() {
    local -a dependencies
    local dynamic
    dynamic=$(LC_ALL=C readelf -d "$1")
    mapfile -t dependencies < <(awk -F '[][]' '/\(NEEDED\)/ {print $2}' <<< "$dynamic")
    queue+=("${dependencies[@]}")
}

for plugin in \
    "$source_plugins"/platforms/{libqxcb.so,libqoffscreen.so,libqwayland*.so} \
    "$source_plugins"/imageformats/{libqico.so,libqjpeg.so} \
    "$source_plugins"/{tls,wayland-decoration-client,wayland-graphics-integration-client,wayland-shell-integration,xcbglintegrations}/*.so; do
    [[ -f $plugin ]] || continue
    relative=${plugin#"$source_plugins/"}
    install -D -m 755 -- "$plugin" "$stage/plugins/$relative"
    add_dependencies "$plugin"
done

while (("${#queue[@]}")); do
    name=${queue[0]}
    queue=("${queue[@]:1}")
    [[ ! -v copied[$name] ]] || continue
    copied[$name]=1
    # Keep glibc and the graphics driver stack from the target system.
    case "$name" in
        ld-linux-*.so.*|libc.so.*|libm.so.*|libmvec.so.*|libdl.so.*|libpthread.so.*|librt.so.*|\
        libresolv.so.*|libGL.so.*|libEGL.so.*|libGLX.so.*|libGLdispatch.so.*|libOpenGL.so.*|\
        libgbm.so.*|libdrm*.so.*) continue ;;
    esac
    library="$source_dir/$name"
    if [[ ! -f $library ]]; then
        library=$(find "$source_dir" -name "$name" -print -quit)
    fi
    if [[ ! -f $library ]]; then
        printf 'Benötigte Bibliothek fehlt: %s\n' "$library" >&2
        exit 1
    fi
    install -m 644 -- "$library" "$stage/lib/$name"
    add_dependencies "$library"
    if command -v dpkg-query >/dev/null; then
        package=$(dpkg-query -S "$(readlink -f -- "$library")" 2>/dev/null | sed -n '1s/: .*//p' || true)
        package=${package%%:*}
        if [[ -n $package && -f /usr/share/doc/$package/copyright ]]; then
            copyrights[$package]=1
        fi
    fi
done

for package in "${!copyrights[@]}"; do
    install -D -m 644 -- "/usr/share/doc/$package/copyright" "$stage/lib/licenses/$package.txt"
done

for directory in lib plugins; do
    mkdir -p -- "$root/$directory/$runtime"
    find "$root/$directory/$runtime" -mindepth 1 -maxdepth 1 ! -name .gitkeep -exec rm -rf -- {} +
    cp -a -- "$stage/$directory/." "$root/$directory/$runtime/"
done
printf 'Qt-Laufzeit bereit: lib/%s und plugins/%s\n' "$runtime" "$runtime"
