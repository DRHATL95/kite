# FFmpeg for Windows MSVC: research

Checked 2026-11-26/27 against primary sources. FFmpeg source links point at the `release/7.1` branch.
"Unconfirmed" means no primary source was found; "inferred" means read out of source code, not stated in docs.

## Short answers

| Question | Answer |
|---|---|
| FFmpeg 7.1 latest | **7.1.5** (2026-06-20), the version `scripts/ci/build-ffmpeg.sh` already pins. Newest overall is 9.1 (2026-11-20). |
| MSVC build | Supported: MSYS2 shell started from a VS command prompt, plus NASM, then `./configure --toolchain=msvc`. |
| `--disable-autodetect` | **Turns D3D11VA off.** `d3d11va`, `d3d12va` and `dxva2` are in the autodetect list. Add `--enable-d3d11va` explicitly. |
| Which hwaccels | Enable **both** `h264_d3d11va` and `h264_d3d11va2`. The decoder only offers `AV_PIX_FMT_D3D11` when the first is on, and the hwaccel that implements it is the second. |
| D3D12VA in 7.1 | Yes, `h264_d3d12va` exists. Not needed. |
| Import libs | Yes, `avcodec.lib` etc. are produced, but `make install` puts them in **`bin/`**, not `lib/`. |
| ffmpeg-the-third on MSVC | `FFMPEG_DIR` with `include/` and `lib/` (import `.lib`s), DLLs on `PATH` at run time, libclang for bindgen. Falls back to vcpkg, then pkg-config. Supports FFmpeg 5.1 to 9.0. |
| BtbN 7.1 | **No longer built.** Daily builds are now master, 8.1 and 9.0. Last 7.1 build is the 2026-07-31 monthly. BtbN "lgpl" is **LGPLv3** (`--enable-version3`). |
| gyan.dev | GPLv3 builds; an LGPL variant is mentioned on the page. Not minimal. |
| vcpkg | Port is at FFmpeg **9.1**, builds with MSVC via its own MSYS2 and NASM, LGPL by default, but has no `--disable-everything`. |
| Hardware frames | `ffmpeg-sys-the-third` binds `hwcontext.h`, enough for D3D11VA decode with CPU readback. The safe crate has no wrapper; use raw `sys` calls. |
| Signing | Each tarball has a `.asc`; key fingerprint `FCF9 86EA 15E6 E293 A564 4F10 B432 2F04 D676 58D8` on ffmpeg.org/download.html. |

## 1. Building FFmpeg 7.1.x with MSVC

### Official guidance

From `doc/platform.texi`, section "Microsoft Visual C++ or Intel C++ Compiler for Windows"
(<https://github.com/FFmpeg/FFmpeg/blob/release/7.1/doc/platform.texi>, rendered at <https://ffmpeg.org/platform.html>):

- "FFmpeg can be built with MSVC 2013 or later."
- Prerequisites: MSYS2 and NASM ("also available via MSYS2's package manager").
- "To set up a proper environment in MSYS2, you need to run `msys_shell.bat` from the Visual Studio or Intel Compiler command prompt." The point is that `cl.exe`, `link.exe`, `LIB` and `INCLUDE` are inherited by the MSYS2 shell. Current MSYS2 ships `msys2_shell.cmd`, which needs `-use-full-path` to inherit `PATH`; that flag is MSYS2 behaviour and is **unconfirmed** here from a primary source.
- Build: `./configure --toolchain=msvc`, `make`, `make install`.
- "If you wish to compile shared libraries, add `--enable-shared`... you cannot compile static and shared libraries at the same time, and enabling shared libraries will automatically disable the static ones."
- The doc's "tested with" list stops at Visual Studio 2013; "anything else is not officially supported". In practice vcpkg builds current FFmpeg with current MSVC this way (section 3).

What `--toolchain=msvc` selects, from `configure` (<https://github.com/FFmpeg/FFmpeg/blob/release/7.1/configure>): `cl.exe` as compiler, `compat/windows/mslink` as linker wrapper, `lib.exe` as archiver, `dumpbin.exe -symbols` as `nm`. The default x86 assembler is `nasm`.

Tools needed in the MSYS2 shell: `make`, `nasm`, plus the usual `diffutils`/`pkgconf` that `configure` expects. The exact MSYS2 package list is **unconfirmed** from FFmpeg docs; vcpkg's port acquires MSYS2 with `automake` plus its defaults.

### Configure line (LGPL, shared, H.264 + D3D11VA only)

```sh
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
make -j"$(nproc)" && make install
```

This is the existing Linux line from `scripts/ci/build-ffmpeg.sh` plus the toolchain and D3D11VA options. It has not been run; treat it as the starting point for the spike. Why each added piece:

- **No `--enable-gpl`, `--enable-nonfree`, `--enable-version3`** keeps it LGPL v2.1 or later, matching the check already in the Linux script.
- **`--enable-d3d11va` is required with `--disable-autodetect`.** `d3d11va`, `d3d12va` and `dxva2` are members of `HWACCEL_AUTODETECT_LIBRARY_LIST`, which is part of `AUTODETECT_LIBS`. The help text marks them `[autodetect]`. An explicitly enabled one is marked "requested", and configure dies with "requested but not found" if the headers are missing, which is the behaviour you want in CI.
  Source: `configure` lines around 347, 1991 and 4476.
- **`--disable-everything` removes all hwaccels** (it unsets every component list: decoders, parsers, hwaccels, ...), so they must be re-enabled by name.
- **Both hwaccel names are needed.**
  - `h264_d3d11va` is the legacy API, pixel format `AV_PIX_FMT_D3D11VA_VLD`.
  - `h264_d3d11va2` is the `AVHWDeviceContext` API, pixel format `AV_PIX_FMT_D3D11`.
  - In `h264_slice.c` the decoder adds **both** `AV_PIX_FMT_D3D11VA_VLD` and `AV_PIX_FMT_D3D11` to the `get_format` list under `#if CONFIG_H264_D3D11VA_HWACCEL` only. There is no separate `CONFIG_H264_D3D11VA2_HWACCEL` branch there. So enabling only `h264_d3d11va2` would build the hwaccel but never offer its format. Inferred from source.
  Sources: <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/libavcodec/dxva2_h264.c> (lines 538 to 560), <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/libavcodec/h264_slice.c> (lines 893 to 900), <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/libavcodec/h264dec.c> (lines 1137 to 1148).
- Both select `h264_decoder` and depend on `d3d11va`, whose own check is `dxva_h ID3D11VideoDecoder ID3D11VideoContext` (Windows SDK headers).
- **D3D12VA**: present in 7.1 (`--disable-d3d12va` option, `h264_d3d12va_hwaccel`, `AV_PIX_FMT_D3D12`). Not needed for this plan; leave it off.
- **swscale**: the Linux script's comment says Kite uses swscale. It is a library, not a component, so `--disable-everything` leaves it built. If NV12 goes straight to a shader on Windows it could be dropped with `--disable-swscale`; decide in the spike.
- **`--target-os=win64`**: configure handles `win32|win64` together in the MSVC branch. Whether the option is needed when running inside MSYS2 is **unconfirmed**; vcpkg passes `--target-os=win32` even for x64.

### Output layout and import libraries

- DLL names carry the major version: `avcodec-61.dll`, `avutil-59.dll` for 7.1 (`SLIBNAME_WITH_MAJOR`). `shlibdir` defaults to `bindir`.
- The MSVC link step passes `-implib:$(SUBDIR)$(SLIBNAME:$(SLIBSUF)=.lib)`, so each library gets a real MSVC import library named `avcodec.lib`, `avutil.lib`, and so on.
- **Install location is the catch.** `SLIB_INSTALL_EXTRA_SHLIB` (the `.lib`) is installed into `$(SHLIBDIR)`, which is `bin/`. `SLIB_INSTALL_EXTRA_LIB` (the `.def`) goes to `$(LIBDIR)`. After `make install`: `bin/avcodec-61.dll`, `bin/avcodec.lib`, `lib/avcodec-61.def`, `include/...`.
  Sources: `configure` lines 5893 to 5903, <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/ffbuild/library.mak> (lines 81 to 87).
- `ffmpeg-sys-the-third` looks in `$FFMPEG_DIR/lib`. So the build script must copy `bin/*.lib` into `lib/` (or the link step fails with "cannot open avcodec.lib"). Inferred by putting the two sources together; verify in the spike.

## 2. `ffmpeg-the-third` v6 on Windows MSVC

Kite's `Cargo.lock` has `ffmpeg-the-third` and `ffmpeg-sys-the-third` at `6.0.0+ffmpeg-9.0` (published 2026-08-09).

- **Supported FFmpeg**: "Currently supported FFmpeg versions: 5.1 - 9.0." 7.1 is inside the range. 9.1 (the current vcpkg port) is not listed.
  Source: <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/README.md>, changelog <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/CHANGELOG.md>.
- **MSRV**: Rust 1.80.
- **How it finds FFmpeg** (`ffmpeg-sys-the-third/build.rs`, in order):
  1. feature `build`: compiles FFmpeg itself (implies `static`). Not useful on MSVC.
  2. env `FFMPEG_DIR`: adds `{FFMPEG_DIR}/lib` as native link search path, links each enabled library by bare name (`avutil`, `avcodec`, ...) as `dylib` (or `static` with the `static` feature), and uses `{FFMPEG_DIR}/include` for headers.
  3. on `target_env = "msvc"`: `vcpkg::find_package("ffmpeg")`, setting `VCPKGRS_DYNAMIC=1` unless `static`.
  4. pkg-config.
  Source: <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/ffmpeg-sys-the-third/build.rs> (`main`, `try_vcpkg`).
- **Expected layout** for `FFMPEG_DIR`: `include/libavcodec/...`, `lib/avcodec.lib` and friends. `bin/` is not read by the build script; the DLLs only need to be on `PATH` (or beside the exe) at run and test time. The crate's own Windows CI adds `$FFMPEG_DIR/bin` to `PATH`.
- **libclang**: the build always runs `bindgen`, so libclang is required. The crate's Windows CI sets `LIBCLANG_PATH` to the LLVM bundled with Visual Studio: `{VS install}\VC\Tools\LLVM\x64\bin`, found via `vswhere`. That works on `windows-latest` with no extra download. On Dave's desktop it needs the VS "C++ Clang tools" component or a separate LLVM install.
  Source: <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/.github/workflows/build.yml> (Windows job).
- **Features**: default enables `avcodec avdevice avfilter avformat swresample swscale`. Each enabled library must exist in the FFmpeg build or linking fails. A decoder-only FFmpeg should build without `avdevice`, `avfilter`, `avformat`, `swresample` (configure `--disable-...`) and the crate should use `default-features = false, features = ["avcodec", "swscale"]` or similar. Check what the existing Linux build does and mirror it.
  Source: <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/ffmpeg-sys-the-third/Cargo.toml>.
- **vcpkg**: there is no cargo feature for it; it is an automatic fallback on MSVC when `FFMPEG_DIR` is unset. Static vcpkg builds get extra system libs linked (`ole32`, `bcrypt`, `user32`, ...).
- The README's "build instructions" link goes to the old `rust-ffmpeg` wiki (<https://github.com/zmwangx/rust-ffmpeg/wiki/Notes-on-building>), not read here.

## 3. Prebuilt options

### BtbN/FFmpeg-Builds

- Variants include `lgpl-shared` for `win64`. Asset naming: `ffmpeg-n9.0-latest-win64-lgpl-shared-9.0.zip` in the floating `latest` release, and `ffmpeg-n7.1.5-12-g1fdbca85aa-win64-lgpl-shared-7.1.zip` in dated `autobuild-YYYY-MM-DD-HH-MM` releases.
- **7.1 is gone from current builds.** The `latest` release on 2026-11-26 has only `master`, `n8.1` and `n9.0`. The newest dated release with a 7.1 asset is `autobuild-2026-07-31-14-10`; August onward has none.
- Retention: "The last build of each month is kept for two years. The last 14 daily builds are kept." So that July 2026 build should stay until about July 2028.
- It is a branch snapshot (`n7.1.5-12-g1fdbca85aa`, 12 commits past the 7.1.5 tag), not the release tarball.
- Checksums: each release has a `checksums.sha256` asset. No signatures.
- **Licence**: the `lgpl` variants configure with `--enable-version3` and ship `COPYING.LGPLv3`. That is LGPL **v3**, which the current Kite script explicitly rejects (`grep -E -- '--enable-(gpl|nonfree|version3)'`).
- They are full builds with many bundled third-party libraries, not decoder-only. Built with a MinGW cross toolchain in Docker; whether the zip contains MSVC-usable `.lib` import libraries is **unconfirmed** (did not download one).
  Sources: <https://github.com/BtbN/FFmpeg-Builds/blob/master/README.md>, <https://github.com/BtbN/FFmpeg-Builds/blob/master/variants/defaults-lgpl.sh>, <https://github.com/BtbN/FFmpeg-Builds/releases> (releases API, 2026-11-26).

### gyan.dev

- The builds page mentions both GPLv3 and LGPLv3. Which named packages are which, and current versions, were not extracted reliably: **unconfirmed**. Source: <https://www.gyan.dev/ffmpeg/builds/>.
- `ffmpeg-the-third`'s own Windows CI uses gyan's `ffmpeg-VER-full_build-shared.7z` from <https://github.com/GyanD/codexffmpeg/releases> as `FFMPEG_DIR`, which shows that layout links with MSVC. The "full" builds are GPL, so fine for a throwaway compile check, not for shipping.

### vcpkg `ffmpeg` port

- Port version **9.1** (port-version 2) on vcpkg `master`. Pinning 7.1.x needs a vcpkg baseline or version override from when the port was at 7.1; exact baseline **unconfirmed**. 9.1 is also outside the crate's stated 5.1 to 9.0 range.
- How it builds on Windows: acquires its own MSYS2 (`vcpkg_acquire_msys(MSYS_ROOT PACKAGES automake)`) and NASM (`vcpkg_find_acquire_program(NASM)`), then runs `configure --toolchain=msvc`. Source is fetched from the FFmpeg git tag `n${VERSION}` with a pinned SHA512.
- Base options: `--enable-pic --disable-doc --enable-runtime-cpudetect --disable-autodetect`, and on Windows `--target-os=win32 --enable-w32threads --enable-d3d11va --enable-d3d12va --enable-dxva2 --enable-mediafoundation`. So **D3D11VA is always on** for Windows; there is no feature to toggle.
- Licence: LGPL unless the `gpl`, `version3` or `nonfree` features are chosen (they add `--enable-gpl` and `--enable-version3`). Keep to `ffmpeg[core,avcodec,swscale]`.
- Minimal: **not possible with the stock port.** There is no `--disable-everything`; every built-in decoder, demuxer and filter of the selected libraries is compiled. A decoder-only build needs an overlay port.
- Dave's desktop already has vcpkg (`VCPKG_ROOT=C:\Dev\Tools\vcpkg`), so this is the quickest way to get *an* MSVC FFmpeg for a first compile.
  Sources: <https://github.com/microsoft/vcpkg/blob/master/ports/ffmpeg/portfile.cmake>, <https://github.com/microsoft/vcpkg/blob/master/ports/ffmpeg/vcpkg.json>.

### Recommendation

| Option | Reproducibility | Provenance | Effort | CI on `windows-latest` | Verdict |
|---|---|---|---|---|---|
| Build 7.1.5 from signed tarball with MSVC | High: pinned version, pinned SHA256, own configure line, same as Linux | Best: ffmpeg.org tarball, GPG-signed, LGPL v2.1+ checked by script | Highest: MSYS2 + NASM + VS env plumbing, `.lib` copy step | Good: runner has VS and its LLVM; add MSYS2 and NASM; cache the output keyed on version and configure line | **Ship this.** Only option that is minimal, LGPL v2.1+ and matches Linux. |
| vcpkg stock port | Medium: pinned by baseline, but currently 9.1 | Good: Microsoft-maintained recipe, source hash pinned | Low: one command, MSYS2 handled for you | Good but slow (full build, tens of minutes) unless binary caching is set up | Use for the **first spike compile** only. Too big to ship, wrong version. |
| vcpkg overlay port with `--disable-everything` | High | Good | Medium: maintain a forked portfile | Good | Fallback if hand-rolled MSYS2 plumbing proves fragile. |
| BtbN `lgpl-shared` 7.1 | Low: 7.1 builds stopped July 2026, snapshot not a release, expires 2028 | Weak: third-party binaries, SHA256 only | Lowest | Easy | **Do not ship**: LGPLv3, full-fat, dead branch. |
| gyan.dev | Low | Weak: third-party binaries | Lowest | Easy | Compile checks only. |

This changes the earlier choice put to Dave ("signed tarball, or hash-pinned BtbN LGPL build"): the BtbN leg is no longer a like-for-like alternative, because it is LGPLv3 and 7.1 is discontinued there.

## 4. D3D11VA decode with frames ending in CPU memory

The official example is `doc/examples/hw_decode.c`: <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/doc/examples/hw_decode.c>. Its steps, with line references to that file:

1. Pick the device type, e.g. `av_hwdevice_find_type_by_name("d3d11va")` giving `AV_HWDEVICE_TYPE_D3D11VA`.
2. Find the decoder's matching hardware config: loop `avcodec_get_hw_config(decoder, i)` until `config->methods & AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX` and `config->device_type == type`; remember `config->pix_fmt` (this is `AV_PIX_FMT_D3D11`). Lines 200 to 212.
3. Set `decoder_ctx->get_format = get_hw_format;` where the callback walks the offered list and returns the remembered hardware format, or `AV_PIX_FMT_NONE` if absent. Lines 63 to 75 and 221.
4. `av_hwdevice_ctx_create(&hw_device_ctx, type, NULL, NULL, 0)` then `ctx->hw_device_ctx = av_buffer_ref(hw_device_ctx)`. Lines 53 to 58. Must be set before `avcodec_open2`.
5. Decode as usual with `avcodec_send_packet` / `avcodec_receive_frame`.
6. If `frame->format == hw_pix_fmt`, call `av_hwframe_transfer_data(sw_frame, frame, 0)` to copy into system memory, otherwise use the frame directly. Line 110.

Notes:

- The example sizes its output buffer from `sw_frame->format`, so the software format is whatever the device hands back. NV12 for 8-bit H.264 on D3D11VA is the normal result but the example does not state it; assert it in the spike. To force a format, set `sw_frame->format` before the transfer (see `av_hwframe_transfer_get_formats` in <https://github.com/FFmpeg/FFmpeg/blob/release/7.1/libavutil/hwcontext.h>).
- The decoder falls back to software when `get_format` does not return the hardware format, so one code path can serve machines without D3D11VA.
- Copy `pts` and other properties yourself (`av_frame_copy_props`), as the transfer only moves pixel data.

### Rust side

- `ffmpeg-sys-the-third` generates bindings for `hwcontext.h` and `hwcontext_drm.h` only. `av_hwdevice_ctx_create`, `av_hwframe_transfer_data`, `AVHWDeviceType`, `avcodec_get_hw_config` and the `AVCodecContext.get_format` / `hw_device_ctx` fields are all covered, because they live in `hwcontext.h` and `avcodec.h`.
- `hwcontext_d3d11va.h` is **not** bound, so `AVD3D11VADeviceContext` and direct texture access are unavailable without extra bindings. Not needed for CPU readback; needed later only if frames are to be shared with Avalonia as D3D11 textures.
- The safe `ffmpeg-the-third` crate has no hardware-context module (no `hw*` files in `src/`). Expect a small `unsafe` block using `ffmpeg_the_third::ffi::*` on the raw `AVCodecContext` pointer, with an `extern "C"` `get_format` callback.
  Sources: <https://github.com/shssoichiro/ffmpeg-the-third/blob/master/ffmpeg-sys-the-third/build.rs> (`AVUTIL_HEADERS`), repo tree <https://github.com/shssoichiro/ffmpeg-the-third/tree/master/src>.

## 5. Release signing

- <https://ffmpeg.org/download.html> lists each release with a `.tar.xz` and a `.tar.xz.asc`, for example `https://ffmpeg.org/releases/ffmpeg-7.1.5.tar.xz` and `https://ffmpeg.org/releases/ffmpeg-7.1.5.tar.xz.asc`.
- The same page publishes the signing key (`ffmpeg-devel.asc`) and its fingerprint: `FCF9 86EA 15E6 E293 A564 4F10 B432 2F04 D676 58D8`.
- The existing Linux script verifies a pinned SHA256 only. Verifying the `.asc` once when bumping the version, then pinning the SHA256, gives the same assurance in CI without importing a key on every run.
- Release dates from that page: 7.1.5 on 2026-06-20, 8.1.3 on 2026-09-21, 9.0.2 on 2026-09-18, 9.1 on 2026-11-20.

## Open items for the spike

1. Run the configure line under MSYS2 from a VS x64 prompt; record the exact MSYS2 packages and shell invocation that work.
2. Confirm `bin/*.lib` after `make install` and that copying them to `lib/` satisfies `ffmpeg-sys-the-third`.
3. Confirm `avcodec_get_hw_config` reports `AV_PIX_FMT_D3D11` with both hwaccels enabled, and that it is missing with only `h264_d3d11va2`.
4. Assert the transferred software format is NV12 and measure the per-frame transfer cost at 1080p60.
5. Decide whether swscale is still needed on Windows.
