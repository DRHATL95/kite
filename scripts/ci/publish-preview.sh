#!/usr/bin/env bash
# publish-preview.sh <tag> <dir> <notesFile> -- publish one Kite Preview Velopack release (one OS, one channel).
#
#   tag    preview-nightly-win | preview-nightly-linux | preview-stable-win | preview-stable-linux
#   dir    pack-preview.sh's outDir
# Needs env RELEASES_REPO and GH_TOKEN (see github-release.sh); both are only checked AFTER validation, so a
# refused tag or dir never reaches gh.
#
# Preview owns exactly four release tags, one per channel and OS, so one OS failing leaves the other OS's
# feed and packages untouched. It never writes nightly, stable, v* or any latest.json (the 1.x updater's).
# Order matters: packages first, the feeds (releases.*.json, RELEASES*) last, so a client that reads the new
# feed finds its packages already there. assets.*.json is vpk's upload manifest and is never published.
set -euo pipefail
die() { echo "publish-preview: $*" >&2; exit 1; }

[ $# -eq 3 ] || die "usage: $0 <tag> <dir> <notesFile>"
tag="$1" dir="$2" notes="$3"
[[ "$tag" =~ ^preview-(nightly|stable)-(win|linux)$ ]] || die "tag must match ^preview-(nightly|stable)-(win|linux)\$, got '$tag'"
channel="${BASH_REMATCH[1]}" os="${BASH_REMATCH[2]}"
[ -d "$dir" ] || die "$dir is not a directory"
[ -f "$notes" ] || die "$notes is not a file"
[ -z "$(find "$dir" -name latest.json -print -quit)" ] || die "$dir contains latest.json (the 1.x updater manifest)"

source "$(dirname "${BASH_SOURCE[0]}")/github-release.sh"

ensure_release "$tag" "Kite Preview $channel ($os)" true "$notes"

shopt -s nullglob
for f in "$dir"/*; do
  [ -f "$f" ] || continue
  case "$(basename "$f")" in releases.*.json|RELEASES*|assets.*.json) continue ;; esac
  replace_asset "$tag" "$f"
done
for f in "$dir"/releases.*.json "$dir"/RELEASES*; do
  [ -f "$f" ] && replace_asset "$tag" "$f"
done

prune_except "$tag" "$dir"
