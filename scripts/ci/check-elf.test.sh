#!/usr/bin/env bash
# Unit test for check-elf.sh (run: bash scripts/ci/check-elf.test.sh)
set -euo pipefail
cd "$(dirname "$0")"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
# ELF64 little-endian header (x86-64, shared object): enough for file(1) to call it ELF
elf() { printf '\x7fELF\x02\x01\x01\0\0\0\0\0\0\0\0\0\x03\0\x3e\0\x01\0\0\0' > "$1"; head -c 40 /dev/zero >> "$1"; }

# ── Case 1: good tree passes ─────────────────────────────────────────────────────
elf "$tmp/Kite.App"; elf "$tmp/liblibkite.so"
bash check-elf.sh "$tmp/Kite.App" "$tmp/liblibkite.so" >/dev/null

# ── Case 2: a CDN error page standing in for an executable fails, and is named ───
printf '<html><body>503 Service Unavailable</body></html>\n' > "$tmp/AppRun.wrapped"
if err="$(bash check-elf.sh "$tmp/Kite.App" "$tmp/AppRun.wrapped" 2>&1)"; then echo "FAIL: non-ELF accepted" >&2; exit 1; fi
case "$err" in *AppRun.wrapped*"not an ELF"*) ;; *) echo "FAIL: wrong message: $err" >&2; exit 1 ;; esac

# ── Case 3: a missing file and no arguments both fail ────────────────────────────
if bash check-elf.sh "$tmp/nope" >/dev/null 2>&1; then echo "FAIL: missing file accepted" >&2; exit 1; fi
if bash check-elf.sh >/dev/null 2>&1; then echo "FAIL: no arguments accepted" >&2; exit 1; fi

echo "PASS"
