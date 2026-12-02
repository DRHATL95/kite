#!/usr/bin/env bash
# build-ffmpeg.sh — build the FFmpeg that Kite's Linux AppImage links and bundles.
#
# Why not the distro's FFmpeg:
#   - Its version depends on the build image (22.04 ships 4.4; ffmpeg-the-third 6 needs 5.1+).
#   - Distro FFmpeg is configured --enable-gpl. The AppImage bundles the libraries it
#     links, so that would put a GPL FFmpeg inside Kite's download.
# This build is LGPL (no --enable-gpl / --enable-nonfree / --enable-version3) and holds
# only what Kite uses: the H.264 decoder and parser, plus swscale, and the CUDA (NVDEC)
# H.264 hwaccel. --disable-autodetect keeps every external library out.
#
# NVDEC: libkite's CUDA decode path (decode_ffmpeg.rs, opt-in via allow_hardware_decode)
# needs the CUDA hwdevice and the h264_nvdec hwaccel. Both come from NVIDIA's
# nv-codec-headers (MIT, header-only): they are built against here and bundle no NVIDIA
# code. At run time FFmpeg dlopen()s libcuda/libnvcuvid from the user's driver, so the
# AppImage gains no NEEDED entry and still decodes in software on a host without one.
# Not enabled (GPL/nonfree or needs the CUDA toolkit): cuda-nvcc, cuda-llvm, libnpp, cuvid.
#
# Usage (as root): build-ffmpeg.sh [prefix]     default prefix: /opt/kite-ffmpeg
# Used by the linux-appimage job in .github/workflows/release.yml.
# Idempotent: does nothing when the prefix already holds this version.
set -euo pipefail

VERSION=7.1.5
# Tarball verified 2026-11-16 against the FFmpeg release signing key
# FCF986EA15E6E293A5644F10B4322F04D67658D8 (ffmpeg-7.1.5.tar.xz.asc: good signature).
SHA256=de668509caf9e35e3cd162473441fdb29538c6d96ed080292b3cf9e6fc5d558f
# nv-codec-headers n12.2.72.0 (commit c69278340ab1d5559c7d7bf0edf615dc33ddbba7, MIT).
# FFmpeg 7.1's configure accepts ffnvcodec >= 12.1.14.0. Pinned URL: the GitHub tag
# archive, since the project publishes no release assets and git.videolan.org's
# snapshots are generated on the fly too. GitHub may regenerate archives with different
# bytes; then the check below fails closed. Re-pin only after confirming
# `gzip -dc <tarball> | git get-tar-commit-id` still prints the commit above.
NVH_VERSION=n12.2.72.0
NVH_SHA256=dbeaec433d93b850714760282f1d0992b1254fc3b5a6cb7d76fc1340a1e47563
PREFIX="${1:-/opt/kite-ffmpeg}"
# Tag the prefix with the feature set, so a prefix built before NVDEC is rebuilt.
STAMP="$VERSION+nvdec"

if [ "$(cat "$PREFIX/.kite-ffmpeg-version" 2>/dev/null)" = "$STAMP" ]; then
  echo "kite-ffmpeg $STAMP already at $PREFIX"
  exit 0
fi

export DEBIAN_FRONTEND=noninteractive
apt-get install -y --no-install-recommends build-essential nasm pkg-config curl xz-utils ca-certificates

work="$(mktemp -d)"
trap 'rm -r "$work"' EXIT
cd "$work"
curl -fsSL -o "nv-codec-headers-$NVH_VERSION.tar.gz" \
  "https://github.com/FFmpeg/nv-codec-headers/archive/refs/tags/$NVH_VERSION.tar.gz"
echo "$NVH_SHA256  nv-codec-headers-$NVH_VERSION.tar.gz" | sha256sum -c -
tar -xf "nv-codec-headers-$NVH_VERSION.tar.gz"
# Private prefix inside the temp dir: configure reads it, nothing ships from it.
make -C "nv-codec-headers-$NVH_VERSION" PREFIX="$work/nvh" install
curl -fsSLO "https://ffmpeg.org/releases/ffmpeg-$VERSION.tar.xz"
echo "$SHA256  ffmpeg-$VERSION.tar.xz" | sha256sum -c -
tar -xf "ffmpeg-$VERSION.tar.xz"
cd "ffmpeg-$VERSION"

PKG_CONFIG_PATH="$work/nvh/lib/pkgconfig" ./configure \
  --prefix="$PREFIX" \
  --enable-shared --disable-static \
  --disable-programs --disable-doc --disable-debug \
  --disable-autodetect \
  --disable-everything \
  --enable-decoder=h264 --enable-parser=h264 \
  --enable-ffnvcodec --enable-cuda --enable-nvdec --enable-hwaccel=h264_nvdec
# Fail closed if a later edit ever turns this into a GPL or nonfree build.
if grep -q -E -- '--enable-(gpl|nonfree|version3)' ffbuild/config.mak; then
  echo "refusing to build: configuration is not LGPL" >&2
  exit 1
fi
# Fail closed if the NVDEC hwaccel did not make it in (e.g. headers not found).
if ! grep -q -E '^#define CONFIG_H264_NVDEC_HWACCEL 1$' config_components.h; then
  echo "refusing to build: h264_nvdec hwaccel is not enabled" >&2
  exit 1
fi
make -j"$(nproc)"
make install
echo "$STAMP" > "$PREFIX/.kite-ffmpeg-version"
echo "kite-ffmpeg $STAMP installed at $PREFIX"
