#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
project="$script_dir/Photobox.Bridge.ApiServer/Photobox.Bridge.ApiServer.csproj"
output="$script_dir/artifacts/linux-x64"

dotnet publish "$project" \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained true \
  --output "$output" \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:PublishTrimmed=false \
  -p:DebugType=None \
  -p:DebugSymbols=false

chmod +x "$output/Photobox.Bridge.ApiServer"
