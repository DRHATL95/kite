#!/usr/bin/env bash
# preview-version.sh [props] -- Kite Preview version, channel and whether to publish, as GITHUB_OUTPUT lines.
# Reads GITHUB_EVENT_NAME, GITHUB_REF, GITHUB_REF_NAME, GITHUB_RUN_NUMBER and <KiteVersion> from
# app/Directory.Build.props (or the file given as $1).
#   tag preview-vX.Y.Z-preview.N -> version X.Y.Z-preview.N  channel stable   publish true
#   pull_request              -> version <KiteVersion>-pr.<n>      channel none     publish false
#   otherwise                 -> version <KiteVersion>-nightly.<n> channel nightly  publish true
# Any other tag exits 1: this workflow must never publish under a name it did not derive. In particular a bare
# X.Y.Z (or any other prerelease) would outrank every later X.Y.Z-preview.N and stall upgrade-only clients.
# Numeric identifiers follow SemVer: no leading zeros.
set -euo pipefail
die() { echo "preview-version: $*" >&2; exit 1; }

props="${1:-$(dirname "${BASH_SOURCE[0]}")/../../app/Directory.Build.props}"
num='(0|[1-9][0-9]*)'
semver="$num\.$num\.$num-preview\.$num"

if [[ "${GITHUB_REF:-}" == refs/tags/* ]]; then
  tag="${GITHUB_REF_NAME:?}"
  [[ "$tag" =~ ^preview-v($semver)$ ]] || die "tag '$tag' is not preview-v<major.minor.patch>-preview.<n>"
  printf 'version=%s\nchannel=stable\npublish=true\n' "${BASH_REMATCH[1]}"
  exit 0
fi

base="$(sed -n 's:.*<KiteVersion>\(.*\)</KiteVersion>.*:\1:p' "$props" | head -n1 | tr -d '\r')"
[[ "$base" =~ ^$num\.$num\.$num$ ]] || die "no usable <KiteVersion> in $props (got '$base')"
run="${GITHUB_RUN_NUMBER:?}"
if [ "${GITHUB_EVENT_NAME:-}" = pull_request ]; then
  printf 'version=%s-pr.%s\nchannel=none\npublish=false\n' "$base" "$run"
else
  printf 'version=%s-nightly.%s\nchannel=nightly\npublish=true\n' "$base" "$run"
fi
