#!/usr/bin/env bash
# Unit test for preview-version.sh (run: bash scripts/ci/preview-version.test.sh)
set -euo pipefail
cd "$(dirname "$0")"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
props="$tmp/Directory.Build.props"
printf '<Project>\n  <PropertyGroup>\n    <KiteVersion>2.0.0</KiteVersion>\n    <Version>$(KiteVersion)-dev</Version>\n  </PropertyGroup>\n</Project>\n' > "$props"

# run <event> <ref> <ref_name> <run_number> — a clean environment, so nothing leaks in from the runner
run() {
  env -i PATH="$PATH" GITHUB_EVENT_NAME="$1" GITHUB_REF="$2" GITHUB_REF_NAME="$3" GITHUB_RUN_NUMBER="$4" \
    bash preview-version.sh "$props"
}
want() { # <label> <expected output> <actual output>
  [ "$2" = "$3" ] || { echo "FAIL $1: wanted [$2] got [$3]" >&2; exit 1; }
}
refuses() { # <label> <event> <ref> <ref_name>
  if out="$(run "$2" "$3" "$4" 1 2>&1)"; then echo "FAIL $1: exited 0: $out" >&2; exit 1; fi
}

# ── Case 1: nightly (push to dev) ────────────────────────────────────────────────
want nightly $'version=2.0.0-nightly.42\nchannel=nightly\npublish=true' \
  "$(run push refs/heads/dev dev 42)"

# ── Case 2: stable (preview-v tag) ───────────────────────────────────────────────
want stable $'version=2.0.0-preview.3\nchannel=stable\npublish=true' \
  "$(run push refs/tags/preview-v2.0.0-preview.3 preview-v2.0.0-preview.3 9)"

# ── Case 3: pull request builds, never publishes ─────────────────────────────────
want pr $'version=2.0.0-pr.7\nchannel=none\npublish=false' \
  "$(run pull_request refs/pull/5/merge 5/merge 7)"

# ── Case 4: tags that are not preview-vX.Y.Z-preview.N (no leading zeros) are refused; a bare 2.0.0 would outrank every later 2.0.0-preview.N ─────────────
refuses 'two-part'  push refs/tags/preview-v2.0 preview-v2.0
refuses 'v tag'     push refs/tags/v2.0.0 v2.0.0
refuses 'no prefix' push refs/tags/2.0.0 2.0.0
refuses 'junk'      push 'refs/tags/preview-v2.0.0;id' 'preview-v2.0.0;id'
refuses 'stable semver'   push refs/tags/preview-v2.0.0 preview-v2.0.0
refuses 'other prerelease' push refs/tags/preview-v2.0.0-nightly.5 preview-v2.0.0-nightly.5
refuses 'leading zero'     push refs/tags/preview-v2.0.0-preview.03 preview-v2.0.0-preview.03
refuses 'dot is literal'   push refs/tags/preview-v2x0x0-previewx3 preview-v2x0x0-previewx3

# ── Case 5: a props file without KiteVersion is refused ──────────────────────────
printf '<Project/>\n' > "$tmp/empty.props"
if env -i PATH="$PATH" GITHUB_EVENT_NAME=push GITHUB_REF=refs/heads/dev GITHUB_REF_NAME=dev GITHUB_RUN_NUMBER=1 \
     bash preview-version.sh "$tmp/empty.props" >/dev/null 2>&1; then echo "FAIL no KiteVersion: exited 0" >&2; exit 1; fi

echo "PASS"
