#!/usr/bin/env bash
# Reproducible, shared-only FFmpeg 8.1.3 payload for the existing AutoGen 8.1 ABI.
# Source: https://ffmpeg.org/releases/ffmpeg-8.1.3.tar.xz
# SHA-256: 7138d28c96d9d3e3af4ee3d8cad72741f8ffb40da90c1112235dea3ecd3178a3
# Verify its detached signature with FFmpeg release key
# FCF986EA15E6E293A5644F10B4322F04D67658D8 before extracting.
#
# Usage: build-macos-ffmpeg.sh <arm64|x64> <source-dir> <build-dir>
# Run each architecture in a separate build directory. On this repository's
# Apple test host, source/build/scratch directories must be on the Nova volume.
# FFMPEG_MAC_TOOL_DIR, FFMPEG_MAC_SDKROOT and FFMPEG_MAC_JOBS override host tools.
set -euo pipefail

FFMPEG_ARCH="${1:?expected arm64 or x64}"
FFMPEG_SOURCE="$(cd "${2:?expected source directory}" && pwd)"
FFMPEG_BUILD="${3:?expected separate build directory}"
FFMPEG_TOOLS="${FFMPEG_MAC_TOOL_DIR:-/Library/Developer/CommandLineTools/usr/bin}"
FFMPEG_SDK="${FFMPEG_MAC_SDKROOT:-/Library/Developer/CommandLineTools/SDKs/MacOSX.sdk}"
FFMPEG_JOBS="${FFMPEG_MAC_JOBS:-8}"

case "$FFMPEG_ARCH" in
  arm64) FFMPEG_CONFIG_ARCH=aarch64; FFMPEG_CLANG_ARCH=arm64 ;;
  x64) FFMPEG_CONFIG_ARCH=x86_64; FFMPEG_CLANG_ARCH=x86_64 ;;
  *) echo 'expected arm64 or x64' >&2; exit 2 ;;
esac
test "$(cat "$FFMPEG_SOURCE/VERSION")" = '8.1.3'
test -x "$FFMPEG_TOOLS/clang"
test -x "$FFMPEG_TOOLS/make"
test -d "$FFMPEG_SDK"
mkdir -p "$FFMPEG_BUILD"
FFMPEG_BUILD="$(cd "$FFMPEG_BUILD" && pwd)"
test "$FFMPEG_SOURCE" != "$FFMPEG_BUILD"
# FFmpeg stores compiler commands in make variables; spaces in tool/source/build
# paths are not supported by its configure/build system.
case "$FFMPEG_SOURCE$FFMPEG_BUILD$FFMPEG_TOOLS$FFMPEG_SDK" in
  *' '*) echo 'FFmpeg build paths must not contain spaces' >&2; exit 2 ;;
esac
mkdir -p "$FFMPEG_BUILD/tmp" "$FFMPEG_BUILD/payload"
export TMPDIR="$FFMPEG_BUILD/tmp"
# Avoid /usr/bin developer-tool shims invoking a differently selected Xcode.
export PATH="$FFMPEG_TOOLS:/usr/bin:/bin:/usr/sbin:/sbin"
cd "$FFMPEG_BUILD"

FFMPEG_TARGET_CC="$FFMPEG_TOOLS/clang -arch $FFMPEG_CLANG_ARCH -isysroot $FFMPEG_SDK"
FFMPEG_HOST_CC="$FFMPEG_TOOLS/clang -arch $(uname -m) -isysroot $FFMPEG_SDK"
FFMPEG_CONFIG=(
  --cc="$FFMPEG_TARGET_CC" --ld="$FFMPEG_TARGET_CC"
  --host-cc="$FFMPEG_HOST_CC" --host-ld="$FFMPEG_HOST_CC"
  --ar="$FFMPEG_TOOLS/ar" --ranlib="$FFMPEG_TOOLS/ranlib"
  --nm="$FFMPEG_TOOLS/nm" --pkg-config=/usr/bin/false
  --strip="$FFMPEG_TOOLS/strip"
  --target-os=darwin --arch="$FFMPEG_CONFIG_ARCH" --enable-cross-compile
  --prefix="$FFMPEG_BUILD/install" --install-name-dir=@rpath
  --enable-shared --disable-static --disable-programs --disable-doc
  --disable-debug --disable-avdevice --disable-autodetect
  --disable-gpl --disable-nonfree --enable-securetransport
  --extra-cflags='-mmacosx-version-min=13.0'
  --extra-ldflags='-mmacosx-version-min=13.0 -Wl,-rpath,@loader_path'
)
# No NASM/Homebrew dependency for the Intel cross-build. Intel runtime/performance
# acceptance is separate from producing its Mach-O payload.
if [ "$FFMPEG_ARCH" = x64 ]; then FFMPEG_CONFIG+=(--disable-x86asm); fi
bash "$FFMPEG_SOURCE/configure" "${FFMPEG_CONFIG[@]}" > configure.log 2>&1
"$FFMPEG_TOOLS/make" -j"$FFMPEG_JOBS" > build.log 2>&1
"$FFMPEG_TOOLS/make" install-libs > install.log 2>&1

for FFMPEG_LIBRARY in avutil.60 swresample.6 swscale.9 avcodec.62 avformat.62 avfilter.11; do
  cp -L "$FFMPEG_BUILD/install/lib/lib$FFMPEG_LIBRARY.dylib" "$FFMPEG_BUILD/payload/"
  codesign --force --sign - "$FFMPEG_BUILD/payload/lib$FFMPEG_LIBRARY.dylib" >> sign.log 2>&1
done
cp "$FFMPEG_SOURCE/COPYING.LGPLv2.1" "$FFMPEG_BUILD/payload/FFmpeg-LICENSE.txt"
shasum -a 256 "$FFMPEG_BUILD/payload/"* > payload.sha256
