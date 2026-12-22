#!/usr/bin/env bash
# Builds the FFmpeg n8.1.x LGPL shared libraries for OpenHarmony (aarch64-linux-ohos
# and x86_64-linux-ohos) with the official OpenHarmony NDK toolchain. This is the
# provenance script for Libraries/openharmony-{arm64,x64}/native/ consumed by the
# HarmonyOS player packaging (entry/libs/<abi>/) and FFmpegNativeLoader.
#
# Environment:
#   Windows host, Git Bash (MSYS). GNU make comes from ezwinports make 4.4.1
#   (https://sourceforge.net/projects/ezwinports/files/make-4.4.1-without-guile-w32-bin.zip,
#   sha256 fb66a02b530f7466f6222ce53c0b602c5288e601547a034e4156a512dd895ee7) —
#   FFmpeg 8.1 has no ninja generator support, and Git Bash ships no make.
#
# Host-compiler bootstrap (configure requires a C11 host compiler even when only
# cross-building): the NDK clang drives an x86_64-pc-windows-msvc toolchain via
# lld-link against the local VS/WinSDK headers+libs. MSYS programs cannot receive
# space-containing paths through configure's multi-word --host-cc, and FFmpeg embeds
# the full configure command line into its binaries (avformat_configuration), so the
# build must reference ONLY neutral, space-free junction paths. Create them first
# (one-time):
#   powershell -NoProfile -Command "New-Item -ItemType Junction -Path C:\ohost-ndk \
#     -Target '<OpenHarmony SDK>/13/native'; New-Item -ItemType Junction -Path C:\ohost-msvc \
#     -Target '<VS MSVC tools dir>'; New-Item -ItemType Junction -Path C:\ohost-sdk \
#     -Target 'C:\Program Files (x86)\Windows Kits\10'"
#
# Usage:
#   bash build-openharmony-ffmpeg.sh <aarch64|x86_64> <source-dir> <ndk-root> <make> <out-dir>
# Defaults point at the layout used for the 2026-09 N8 build.

set -euo pipefail

ABI="${1:-aarch64}"
SRC="${2:-$(cygpath -u "$LOCALAPPDATA/Temp/ffmpeg-ohos/ffmpeg-8.1.2")}"
# Default via the C:/ohost-ndk junction — see the header note: the configure line is
# embedded into the produced libraries, so it must not contain user-specific paths.
NDK_U="${3:-/c/ohost-ndk}"
MAKE="${4:-$(cygpath -u "$LOCALAPPDATA/Temp/ffmpeg-ohos/ezmake/bin/make.exe")}"
OUT="${5:-$(dirname "$SRC")/out-$ABI}"

NDK_WIN="$(cygpath -m "$NDK_U")"
TOOL_WIN="$NDK_WIN/llvm/bin"
SYSROOT_WIN="$NDK_WIN/sysroot"
TRIPLE="$ABI-linux-ohos"
NPROC=$(( $(nproc) ))

# Space-free host-toolchain paths (see header). Override if your junctions live elsewhere.
HOST_MSVC='C:/ohost-msvc'
HOST_SDK='C:/ohost-sdk'

CC_ARGS="$TOOL_WIN/clang.exe --target=$TRIPLE --sysroot=$SYSROOT_WIN"
HOST_CC_ARGS="$TOOL_WIN/clang.exe --target=x86_64-pc-windows-msvc -fuse-ld=lld \
-isystem $HOST_MSVC/include \
-isystem $HOST_SDK/Include/10.0.26100.0/ucrt \
-isystem $HOST_SDK/Include/10.0.26100.0/um \
-isystem $HOST_SDK/Include/10.0.26100.0/shared \
-isystem $HOST_SDK/Include/10.0.26100.0/winrt \
-L $HOST_MSVC/lib/x64 \
-L $HOST_SDK/Lib/10.0.26100.0/ucrt/x64 \
-L $HOST_SDK/Lib/10.0.26100.0/um/x64"

mkdir -p "$OUT"
cd "$OUT"

# Component selection mirrors the desktop payload scope (H.264/HEVC/VP8/VP9/AAC/Opus/
# Vorbis/FLAC/MP3, mov/matroska/ogg demux, file+http protocols, the atempo audio filter
# chain) while staying LGPL 2.1 (no GPL postproc, no nonfree). https needs a TLS backend
# that OpenHarmony does not expose to apps; it is intentionally not enabled.
bash "$SRC/configure" \
  --cc="$CC_ARGS" \
  --ld="$CC_ARGS" \
  --host-cc="$HOST_CC_ARGS" \
  --host-ld="$HOST_CC_ARGS" \
  --ar="$TOOL_WIN/llvm-ar.exe" \
  --ranlib="$TOOL_WIN/llvm-ranlib.exe" \
  --strip="$TOOL_WIN/llvm-strip.exe" \
  --enable-cross-compile \
  --target-os=linux \
  --arch=aarch64 \
  --cpu="armv8-a" \
  --enable-shared \
  --disable-static \
  --disable-programs \
  --disable-doc \
  --disable-debug \
  --disable-avdevice \
  --disable-gpl \
  --disable-nonfree \
  --disable-everything \
  --disable-autodetect \
  --disable-iconv \
  --enable-network \
  --enable-pthreads \
  --enable-protocol=file,http,tcp \
  --enable-demuxer=mov,matroska,ogg \
  --enable-decoder=h264,hevc,vp8,vp9,aac,opus,vorbis,flac,mp3 \
  --enable-parser=h264,hevc,vp8,vp9,aac,opus,vorbis,flac,mp3 \
  --enable-bsf=aac_adtstoasc,vorbis_comment \
  --enable-filter=abuffer,abuffersink,aformat,atempo,aresample,null,anull \
  --extra-cflags="-fPIC -O2" \
  --extra-ldflags="-Wl,--build-id=sha1" \
  2>&1 | tee configure.log

# Native make cannot traverse MSYS-style paths (/tmp/..., /c/...): rewrite the
# source/build paths configure recorded into Windows form. Recipes still run through
# Git Bash's sh, which understands both forms.
SRC_WIN="$(cygpath -m "$SRC")"
OUT_WIN="$(cygpath -m "$OUT")"
sed -i "s|$SRC|$SRC_WIN|g; s|$OUT|$OUT_WIN|g" ffbuild/config.mak Makefile

"$MAKE" -j"$NPROC" 2>&1 | tee build.log | tail -3

echo "=== COLLECTING ==="
# Copy the six ABI-major sonames (no unversioned symlinks) plus the LGPL text.
# The sonames are stripped with the NDK's own llvm-strip: (a) the unstripped
# symbol tables carry STT_FILE records with the build machine's SDK paths, which
# the HAP verifier's forbidden-plaintext scan rejects; (b) hvigor strips .so
# entries during packaging anyway, and llvm-strip is idempotent — pre-stripped
# payloads pass through byte-identical, which is what the verifier's SHA-256
# gate proves.
STRIP_TOOL="$TOOL_WIN/llvm-strip.exe"
for p in \
  libavutil/libavutil.so.60 \
  libswresample/libswresample.so.6 \
  libswscale/libswscale.so.9 \
  libavcodec/libavcodec.so.62 \
  libavformat/libavformat.so.62 \
  libavfilter/libavfilter.so.11
do
  cp "$OUT/$p" .
  "$STRIP_TOOL" "./$(basename "$p")"
done
cp "$SRC/COPYING.LGPLv2.1" ./FFmpeg-LICENSE.txt
sha256sum ./*.so.*
echo "=== DONE: $PWD ==="
