#!/usr/bin/env bash
# Versioned local release: build a git tag (or HEAD) into .release/<version>/ from a clean worktree, then point
# .release/current at it. Rollback = run this with the previous tag (or just re-point the symlink: tools/ops/rollback.sh).
#   tools/ops/release.sh v0.2.0
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
REF="${1:?usage: release.sh <git tag or ref>}"
OUT="$ROOT/.release/$REF"
if [ ! -f "$OUT/GolfAssist.Api.dll" ]; then
  WT="$(mktemp -d /tmp/ga-release-XXXX)"
  git -C "$ROOT" worktree add --detach "$WT" "$REF" >/dev/null
  dotnet publish "$WT/src/GolfAssist.Api" -c Release -o "$OUT" --nologo -v q >/dev/null
  git -C "$ROOT" rev-parse "$REF^{commit}" > "$OUT/COMMIT"
  git -C "$ROOT" worktree remove --force "$WT"
fi
ln -sfn "$OUT" "$ROOT/.release/current"
echo "release $REF ($(cat "$OUT/COMMIT")) -> .release/current"
