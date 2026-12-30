#!/bin/bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
app=$("$root/scripts/build-mac.sh" "$scratch/System Load.app")
sample="$scratch/sample.json"
"$app/Contents/MacOS/System Load" --dump "$sample"

for field in cpu cores.0; do
    /usr/bin/plutil -extract "$field" raw "$sample" |
        awk '$1 ~ /^[0-9.]+([eE][-+]?[0-9]+)?$/ && $1 >= 0 && $1 <= 1 { ok=1 } END { exit !ok }'
done
/usr/bin/plutil -extract totalMemory raw -expect integer "$sample" > /dev/null
/usr/bin/plutil -extract usedMemory raw -expect integer "$sample" > /dev/null
/usr/bin/plutil -extract processes.0.id raw -expect integer "$sample" > /dev/null
/usr/bin/plutil -extract storage.available raw -expect integer "$sample" > /dev/null
echo "macOS build, signature and sensor smoke check passed."
