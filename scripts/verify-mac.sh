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

# Codex worktrees often share a checkout basename. Also cover a symlink in Projects.
projects="$scratch/Projects"
repo="$projects/Example"
mkdir -p "$projects"
git -c init.defaultBranch=main init -q "$repo"
GIT_COMMITTER_DATE="2024-01-01T00:00:00Z" git -C "$repo" -c core.hooksPath=/dev/null -c commit.gpgsign=false \
    -c user.name=QA -c user.email=qa@example.invalid commit --allow-empty -qm Baseline
ln -s Example "$projects/Alias"
for checkout in alpha/group bravo/group charlie delta; do
    git -C "$repo" worktree add --quiet --detach "$scratch/$checkout/Example"
done
touch "$scratch/bravo/group/Example/untracked"
git -C "$repo" worktree lock "$scratch/charlie/Example"
mv "$scratch/charlie/Example" "$scratch/missing-locked"
mv "$scratch/delta/Example" "$scratch/missing-prunable"
source_dir="$root/src/SystemLoadMac"
xcrun swiftc -swift-version 6 -parse-as-library -import-objc-header "$source_dir/DarwinBridge.h" \
    "$source_dir/Developer.swift" "$root/tests/SystemLoadMac/CheckoutSmoke.swift" -o "$scratch/checkout-smoke"
"$scratch/checkout-smoke" "$projects"
echo "Worktree identity and status smoke check passed."
