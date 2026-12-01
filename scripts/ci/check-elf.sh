#!/usr/bin/env bash
# check-elf.sh <file>... -- fail unless every file is an ELF binary.
# The bundler downloads parts of an AppImage. A failed download once packed a CDN error page as
# AppRun.wrapped (nightly from #188); it was signed and shipped, and every launch died.
set -euo pipefail
[ $# -gt 0 ] || { echo "usage: $0 <file>..." >&2; exit 1; }
bad=0
for f in "$@"; do
  kind="$(file -b "$f" 2>&1)" || true
  case "$kind" in
    ELF*) ;;
    *) echo "::error::$f is not an ELF executable: $kind"; bad=1 ;;
  esac
done
exit $bad
