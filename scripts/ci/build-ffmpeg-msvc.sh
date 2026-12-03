#!/usr/bin/env bash
# build-ffmpeg-msvc.sh — build the FFmpeg that Kite's Windows app links and ships:
# x86_64-pc-windows-msvc, the Windows twin of scripts/ci/build-ffmpeg.sh. Same version,
# same pinned tarball hash, same LGPL guard; adds the MSVC toolchain and D3D11VA hardware
# decode.
#
# Run inside an MSYS2 shell that inherited a Visual Studio x64 environment
# (cl.exe, link.exe, LIB, INCLUDE). See build-ffmpeg-msvc.cmd.
#
# Usage: build-ffmpeg-msvc.sh <tarball> <prefix>
# Produces <prefix>/{bin/*.dll, lib/*.lib, include}; <prefix> is FFMPEG_DIR for the app build.
set -euo pipefail

VERSION=7.1.5
# Verified 2026-11-27 against the FFmpeg release signing key
# FCF986EA15E6E293A5644F10B4322F04D67658D8 (good signature); same hash as the Linux script.
SHA256=de668509caf9e35e3cd162473441fdb29538c6d96ed080292b3cf9e6fc5d558f
TARBALL="$1"
PREFIX="$2"

echo "$SHA256  $TARBALL" | sha256sum -c -
# MSYS2's /usr/bin/link (coreutils) shadows MSVC's link.exe; make sure cl's sibling wins.
export PATH="$(dirname "$(command -v cl)"):$PATH"
command -v cl link nasm make

work="$(mktemp -d)"
# cl's mspdbsrv can still hold the tree for a moment; a busy temp dir must not fail a finished build.
trap 'cd /; rm -r "$work" || echo "warning: could not remove $work" >&2' EXIT
tar -xf "$TARBALL" -C "$work"
cd "$work/ffmpeg-$VERSION"

./configure \
  --toolchain=msvc --arch=x86_64 --target-os=win64 \
  --prefix="$PREFIX" \
  --enable-shared --disable-static \
  --disable-programs --disable-doc --disable-debug \
  --disable-autodetect \
  --disable-everything \
  --enable-decoder=h264 --enable-parser=h264 \
  --enable-d3d11va \
  --enable-hwaccel=h264_d3d11va --enable-hwaccel=h264_d3d11va2
# Fail closed if a later edit ever turns this into a GPL or nonfree build.
if grep -q -E -- '--enable-(gpl|nonfree|version3)' ffbuild/config.mak; then
  echo "refusing to build: configuration is not LGPL" >&2
  exit 1
fi
grep -E 'CONFIG_(D3D11VA|H264_D3D11VA_HWACCEL|H264_D3D11VA2_HWACCEL|H264_DECODER) ' config_components.h config.h || true
time make -j"$(nproc)"
make install
# MSVC import libraries install into bin/; ffmpeg-sys-the-third reads $FFMPEG_DIR/lib.
cp "$PREFIX"/bin/*.lib "$PREFIX/lib/"
echo "$VERSION" > "$PREFIX/.kite-ffmpeg-version"
ls -la "$PREFIX/bin" "$PREFIX/lib"
