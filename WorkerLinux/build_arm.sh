#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
project="$script_dir/Photobox.CameraBridge.Gphoto2/Photobox.CameraBridge.Gphoto2.csproj"
output="$script_dir/artifacts/linux-arm64"

dotnet publish "$project" \
  --configuration Release \
  --runtime linux-arm64 \
  --self-contained true \
  --output "$output" \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:PublishTrimmed=false \
  -p:DebugType=None \
  -p:DebugSymbols=false

chmod +x "$output/CameraWorker"

bash "$script_dir/bundle_gphoto2.sh" arm64 "$output"
bash "$script_dir/bundle_v4l-utils.sh" arm64 "$output"
bash "$script_dir/build_ui.sh" arm64 "$output"
