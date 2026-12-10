#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"

dotnet publish "$script_dir/CameraBridgeCli.csproj" \
  --configuration Release \
  --runtime linux-arm64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:DebugType=None \
  --output "$script_dir/artifacts/linux-arm64"
