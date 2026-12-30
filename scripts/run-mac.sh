#!/bin/bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
app=$("$root/scripts/build-mac.sh" "$@")
open "$app"
