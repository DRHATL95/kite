#!/usr/bin/env bash
# Unit test for publish-preview.sh (run: bash scripts/ci/publish-preview.test.sh)
# gh is a stub first on PATH that records every call; GH_TOKEN is unset, so nothing can reach GitHub.
set -euo pipefail
cd "$(dirname "$0")"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
mkdir "$tmp/bin"
cat > "$tmp/bin/gh" <<'STUB'
#!/usr/bin/env bash
echo "$*" >> "$GH_CALLS"
# `release view <tag>` (existence) fails -> create; `--json assets` lists what is already on the release.
case "$*" in
  *"--json assets"*) printf '%s\n' ${GH_STUB_ASSETS:-} ;;
  "release view"*)   exit 1 ;;
esac
exit 0
STUB
chmod +x "$tmp/bin/gh"
export GH_CALLS="$tmp/calls"
unset GH_TOKEN
notes="$tmp/notes.md"; echo "Kite Preview 2.0.0-nightly.1" > "$notes"

run() { # <tag> <dir> — clean env apart from PATH and what we pass
  env -i PATH="$tmp/bin:$PATH" GH_CALLS="$GH_CALLS" RELEASES_REPO=o/r "${@:3}" bash publish-preview.sh "$1" "$2" "$notes"
}

# ── Case 1: forbidden tags are refused for the tag, before anything touches gh ───
good="$tmp/good"; mkdir "$good"; echo x > "$good/Kite-Setup.exe"
for tag in nightly stable v1.4.1 preview-nightly preview-stable-mac preview-nightly-win-x; do
  : > "$GH_CALLS"
  if err="$(run "$tag" "$good" 2>&1)"; then echo "FAIL $tag: exited 0" >&2; exit 1; fi
  case "$err" in *"tag must match"*) ;; *) echo "FAIL $tag: refused for the wrong reason: $err" >&2; exit 1 ;; esac
  [ ! -s "$GH_CALLS" ] || { echo "FAIL $tag: gh was called: $(cat "$GH_CALLS")" >&2; exit 1; }
done

# ── Case 2: a dir holding latest.json is refused (also when nested) ──────────────
for where in latest.json sub/latest.json; do
  bad="$tmp/bad"; rm -r "$bad" 2>/dev/null || true; mkdir -p "$bad/sub"; echo x > "$bad/Kite-Setup.exe"; echo '{}' > "$bad/$where"
  : > "$GH_CALLS"
  if err="$(run preview-nightly-win "$bad" 2>&1)"; then echo "FAIL $where: exited 0" >&2; exit 1; fi
  case "$err" in *latest.json*) ;; *) echo "FAIL $where: refused for the wrong reason: $err" >&2; exit 1 ;; esac
  [ ! -s "$GH_CALLS" ] || { echo "FAIL $where: gh was called: $(cat "$GH_CALLS")" >&2; exit 1; }
done

# ── Case 3: happy path. Order: release, packages, feeds LAST, prune; assets.*.json never ──
ok="$tmp/ok"; mkdir "$ok"
for f in Kite-Setup.exe Kite-2.0.0-full.nupkg Kite-Portable.zip releases.nightly.json RELEASES-nightly assets.nightly.json; do echo x > "$ok/$f"; done
: > "$GH_CALLS"
run preview-nightly-win "$ok" GH_TOKEN=fake GH_STUB_ASSETS='Kite-Setup.exe stale-old.nupkg' >/dev/null
calls="$(cat "$GH_CALLS")"
grep -q '^release create preview-nightly-win .*--title Kite Preview nightly (win) .*--prerelease' <<<"$calls" || { echo "FAIL: no prerelease create: $calls" >&2; exit 1; }
! grep -q 'assets\.nightly\.json' <<<"$(grep '^release upload' <<<"$calls")" || { echo "FAIL: assets.*.json uploaded" >&2; exit 1; }
up="$(grep '^release upload' <<<"$calls" | sed -E 's/^release upload [^ ]+ .*\/([^/ ]+) --repo.*/\1/')"
want_up=$'Kite-2.0.0-full.nupkg\nKite-Portable.zip\nKite-Setup.exe\nreleases.nightly.json\nRELEASES-nightly'
[ "$(sort <<<"$up")" = "$(sort <<<"$want_up")" ] || { echo "FAIL: uploaded set differs: $up" >&2; exit 1; }
n="$(wc -l <<<"$up")"; [ "$n" -eq 5 ] || { echo "FAIL: wanted 5 uploads, got $n: $up" >&2; exit 1; }
last2="$(tail -n2 <<<"$up" | LC_ALL=C sort | tr '\n' ' ')"
[ "$last2" = "RELEASES-nightly releases.nightly.json " ] || { echo "FAIL: feeds not uploaded last: $up" >&2; exit 1; }
grep -q 'release delete-asset preview-nightly-win stale-old.nupkg' <<<"$calls" || { echo "FAIL: stale asset not pruned: $calls" >&2; exit 1; }
! grep -q 'delete-asset preview-nightly-win Kite-Setup.exe' <<<"$calls" || { echo "FAIL: current asset pruned" >&2; exit 1; }
[ "$(grep -n 'delete-asset' <<<"$calls" | head -1 | cut -d: -f1)" -gt "$(grep -n 'releases.nightly.json' <<<"$calls" | head -1 | cut -d: -f1)" ] || { echo "FAIL: pruned before the feed swap" >&2; exit 1; }

echo "PASS"
