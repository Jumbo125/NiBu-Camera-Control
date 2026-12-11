#!/bin/bash
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/common.sh"
configuration "$(basename -- "$0" .sh)" "$@" 2>&1
