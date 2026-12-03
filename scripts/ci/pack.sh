#!/usr/bin/env bash
# Pack a NativeAOT publish of Kite.App into a Velopack release.
#
#   scripts/ci/pack.sh <win|linux> <version> <publishDir> <outDir>
#
# publishDir is the output of:
#   dotnet publish app/src/Kite.App -c Release -r <win-x64|linux-x64> -p:Version=<version> -o <publishDir>
# Run it under bash (Git Bash on Windows). Order: verify pins, bundle/verify native deps, vpk pack.
#
# Pins (checked 2026-12-01, Task 3; also recorded in app/Directory.Packages.props). SHA-512, base64, NuGet format;
# they equal nuget.org's catalog packageHash for these two packages.
# The package BYTES are hashed here, not the restore's *.nupkg.sha512 sidecar: `dotnet tool install`
# writes a sidecar for vpk that does NOT equal the hash of the nupkg it stores (observed 2026-12-01,
# bytes verified equal to nuget.org's), so the sidecar is not a usable check for tool packages.
VELOPACK_VERSION=1.2.161
VELOPACK_SHA512='8NAw46NKBFk1rU8wQK4zL1h6Ii7XO6XYEkWyKO2hmGfBUjQ3nUiLcWVi5/IqMUqAcqwjKo1FJf2SZQ/rlulWVQ=='
VPK_SHA512='NZ9I8Fbwlz4bHPlxvWeGKx3TXCEUf4AdPHhUHidppgM3CKVt1bGAHHrdBjCjY0S1uokpl60vA889wAzO2/ixmw=='

# Windows needs, from a Visual Studio install (found via vswhere if not already in the environment):
#   dumpbin on PATH (or in the VS dev environment), and VCToolsRedistDir (the VC++ redistributable folder).
# Linux needs: patchelf, ldd.
set -euo pipefail

die() { echo "pack: $*" >&2; exit 1; }

b64sha512() { openssl dgst -sha512 -binary "$1" | base64 | tr -d '\n'; }

verify_pin() { # id expected-sha512
  local f="${NUGET_PACKAGES:-$HOME/.nuget/packages}/$1/$VELOPACK_VERSION/$1.$VELOPACK_VERSION.nupkg"
  [ -f "$f" ] || die "$f not found (vpk: dotnet tool restore failed; velopack: run dotnet publish first)"
  local got; got="$(b64sha512 "$f")"
  [ "$got" = "$2" ] || die "$1 $VELOPACK_VERSION nupkg SHA-512 mismatch: got $got, pinned $2"
  echo "pin ok: $1 $VELOPACK_VERSION"
}

# --- Windows: VC++ runtime ----------------------------------------------------------------------------
# find_vs_tools sets DUMPBIN (path or "dumpbin") and CRT_DIR (x64 CRT redist folder), both POSIX paths.
find_vs_tools() {
  local vswhere vs v
  DUMPBIN=""; CRT_DIR=""
  if [ -n "${VCToolsRedistDir:-}" ]; then
    CRT_DIR="$(cygpath -u "$VCToolsRedistDir")x64"
  fi
  if command -v dumpbin >/dev/null 2>&1; then DUMPBIN=dumpbin; fi
  if [ -z "$DUMPBIN" ] || [ -z "$CRT_DIR" ]; then
    vswhere="$(command -v vswhere 2>/dev/null || true)"
    [ -n "$vswhere" ] || vswhere="/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe"
    [ -x "$vswhere" ] || die "need dumpbin and VCToolsRedistDir (run from a VS developer environment), and vswhere.exe was not found"
    vs="$("$vswhere" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | tr -d '\r')"
    [ -n "$vs" ] || die "no Visual Studio with the C++ x64 tools found by vswhere"
    vs="$(cygpath -u "$vs")"
    if [ -z "$DUMPBIN" ]; then
      v="$(tr -d '\r\n' < "$vs/VC/Auxiliary/Build/Microsoft.VCToolsVersion.default.txt")"
      DUMPBIN="$vs/VC/Tools/MSVC/$v/bin/Hostx64/x64/dumpbin.exe"
    fi
    if [ -z "$CRT_DIR" ]; then
      v="$(tr -d '\r\n' < "$vs/VC/Auxiliary/Build/Microsoft.VCRedistVersion.default.txt")"
      CRT_DIR="$vs/VC/Redist/MSVC/$v/x64"
    fi
  fi
  command -v "$DUMPBIN" >/dev/null 2>&1 || [ -x "$DUMPBIN" ] || die "dumpbin not found at $DUMPBIN"
  [ -d "$CRT_DIR" ] || die "VC++ redistributable folder not found: $CRT_DIR"
}

# Sets VC_IMPORTS to the distinct VCRUNTIME140*/MSVCP140* DLL names (lower case) imported by any
# exe/dll in $1. A global, not command substitution, so a dumpbin failure really exits the script.
vc_imports() {
  local f all=""
  while read -r f; do
    all+="$("$DUMPBIN" -dependents "$f" | tr -d '\r')"$'\n' || die "dumpbin failed on $f"
  done < <(find "$1" -maxdepth 1 -type f \( -iname '*.exe' -o -iname '*.dll' \))
  # every PE imports kernel32; if none shows up the output was not parsed, and "no VC imports" would be a false pass
  grep -qi '^[[:space:]]*kernel32\.dll' <<<"$all" || die "dumpbin output in $1 not understood (no KERNEL32.dll import seen)"
  VC_IMPORTS="$(grep -iE '^[[:space:]]+(vcruntime140|msvcp140)[a-z0-9_]*\.dll[[:space:]]*$' <<<"$all" | sed -E 's/[[:space:]]+//g' | tr 'A-Z' 'a-z' | sort -u || true)"
}

# Fails if a VC++ runtime DLL is imported but not shipped next to the exe.
check_win_deps() {
  local d missing=0
  vc_imports "$1"
  for d in $VC_IMPORTS; do
    if [ -z "$(find "$1" -maxdepth 1 -iname "$d" -print -quit)" ]; then
      echo "pack: imported but missing from $1: $d" >&2; missing=1
    else
      echo "dependency ok: $d is in publishDir"
    fi
  done
  return $missing
}

# App-local deployment of the VC++ runtime DLLs is permitted by Microsoft's redistributable terms:
# https://learn.microsoft.com/en-us/cpp/windows/determining-which-dlls-to-redistribute
bundle_vc_runtime() {
  local crt f d
  find_vs_tools
  # ponytail: first Microsoft.VC*.CRT match; there is exactly one per redist version
  crt="$(find "$CRT_DIR" -maxdepth 1 -type d -iname 'Microsoft.VC*.CRT' | sort | head -n1)"
  [ -n "$crt" ] || die "no Microsoft.VC*.CRT folder under $CRT_DIR"
  for f in vcruntime140.dll vcruntime140_1.dll; do
    [ -f "$crt/$f" ] && cp "$crt/$f" "$1/"
  done
  # msvcp140*.dll only when something imports it
  vc_imports "$1"
  for d in $(grep '^msvcp140' <<<"$VC_IMPORTS" || true); do
    [ -f "$crt/$d" ] && cp "$crt/$d" "$1/"
  done
  check_win_deps "$1"
}

# --- Linux: relocatable FFmpeg + libkite ----------------------------------------------------------------
LINUX_FFMPEG_RE='/(libav(codec|format|util|filter|device)|libsw(scale|resample))\.so'
bundle_linux_libs() {
  command -v patchelf >/dev/null || die "patchelf not found"
  command -v ldd >/dev/null || die "ldd not found"
  local pub="$1" f out bad=0
  [ -f "$pub/liblibkite.so" ] || die "$pub/liblibkite.so not found"
  shopt -s nullglob
  for f in "$pub/liblibkite.so" "$pub"/libav*.so.* "$pub"/libsw*.so.*; do
    [ -L "$f" ] || patchelf --force-rpath --set-rpath '$ORIGIN' "$f"  # DT_RPATH, see the decoy check below
  done
  shopt -u nullglob
  # Resolve with a hostile LD_LIBRARY_PATH holding copies of the same FFmpeg sonames: 1.x restarts into 2.0 with
  # its own AppImage's library path inherited (seen 2026-12-03: the first session loaded 1.x's FFmpeg, no NVDEC).
  # Only a DT_RPATH, searched before LD_LIBRARY_PATH, keeps the bundled copies first; a DT_RUNPATH loses.
  local decoy; decoy="$(mktemp -d)"
  for f in "$pub"/libav*.so.* "$pub"/libsw*.so.*; do
    if [[ "$f" =~ \.so\.[0-9]+$ ]]; then cp -L "$f" "$decoy/"; fi  # the soname, e.g. libavcodec.so.61
  done
  [ -n "$(ls -A "$decoy")" ] || { echo "pack: no FFmpeg soname found to test the library search order with" >&2; bad=1; }
  out="$(LD_LIBRARY_PATH="$decoy" ldd "$pub/liblibkite.so")"
  echo "$out"
  if grep -q 'not found' <<<"$out"; then echo "pack: ldd reports unresolved libraries" >&2; bad=1; fi
  # no libav line at all (libkite built without FFmpeg) would make the loop below pass without checking anything
  grep -qE "$LINUX_FFMPEG_RE" <<<"$out" || { echo "pack: ldd of liblibkite.so lists no libav*/libsw* library" >&2; bad=1; }
  local real; real="$(realpath "$pub")"
  while read -r path; do
    case "$(dirname "$(realpath "$path")")" in "$real") ;; *) echo "pack: FFmpeg lib resolves outside publishDir: $path" >&2; bad=1;; esac
  done < <(sed -nE 's/^[[:space:]]*[^ ]+ => (\/[^ ]+) .*/\1/p' <<<"$out" | grep -E "$LINUX_FFMPEG_RE" || true)
  return $bad
}

main() {
  [ $# -eq 4 ] || die "usage: $0 <win|linux> <version> <publishDir> <outDir>"
  local os="$1" version="$2" pub out root
  case "$os" in win|linux) ;; *) die "os must be win or linux, got $os" ;; esac
  [ -d "$3" ] || die "publishDir $3 does not exist"
  pub="$(cd "$3" && pwd)"
  mkdir -p "$4"; out="$(cd "$4" && pwd)"
  root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

  (cd "$root/app" && dotnet tool restore)
  verify_pin vpk "$VPK_SHA512"
  verify_pin velopack "$VELOPACK_SHA512"

  local mainexe icon rid
  if [ "$os" = win ]; then
    bundle_vc_runtime "$pub"
    rid=win-x64; mainexe=Kite.App.exe; icon="$root/app/src/Kite.App/Assets/kite.ico"
  else
    bundle_linux_libs "$pub"
    rid=linux-x64; mainexe=Kite.App; icon="$root/icons/icon.png"  # icons/ is 1.x's; moves with Phase 5
  fi

  # dotnet vpk resolves the local tool manifest from app/
  (cd "$root/app" && dotnet vpk "[$os]" pack \
    --packId io.github.drhatl95.kite --packVersion "$version" --packTitle "Kite" \
    --packDir "$pub" --runtime "$rid" --mainExe "$mainexe" --icon "$icon" --outputDir "$out" \
    --exclude '.*\.(pdb|dbg)$')  # vpk's default excludes .pdb only; NativeAOT's Linux .dbg is ~58 MB

  ls -l "$out"
}

main "$@"
