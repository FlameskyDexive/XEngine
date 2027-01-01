#!/usr/bin/env bash
set -euo pipefail

# Builds libxengine_sqlite3mc.so for Linux (x64 or arm64 depending on CC / host).
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PKG_DIR="$(dirname "$SCRIPT_DIR")"
SRC="$SCRIPT_DIR/sqlite3mc/sqlite3mc_amalgamation.c"
ARCH="${1:-$(uname -m)}"
CC="${CC:-cc}"

case "$ARCH" in
  x86_64|amd64|x64) OUT_ARCH="x64" ;;
  aarch64|arm64) OUT_ARCH="arm64" ;;
  *) echo "Unsupported Linux arch: $ARCH" >&2; exit 1 ;;
esac

OUT_DIR="$PKG_DIR/Plugins/Linux/$OUT_ARCH"
mkdir -p "$OUT_DIR"

"$CC" -O2 -fPIC -shared -fvisibility=hidden \
  -DSQLITE_API='__attribute__((visibility("default")))' \
  -DSQLITE_THREADSAFE=2 \
  -DSQLITE_ENABLE_FTS5 \
  -DSQLITE_ENABLE_RTREE \
  -DSQLITE_ENABLE_MATH_FUNCTIONS \
  -DSQLITE_ENABLE_COLUMN_METADATA=1 \
  -DSQLITE_DEFAULT_FOREIGN_KEYS=1 \
  -DSQLITE_DEFAULT_MEMSTATUS=0 \
  -DSQLITE_DQS=0 \
  -DSQLITE_USE_URI=1 \
  -DSQLITE3MC_USE_OS_RNG=1 \
  -DCODEC_TYPE=CODEC_TYPE_CHACHA20 \
  -Wl,--build-id=sha1 \
  -Wl,-soname,libxengine_sqlite3mc.so \
  -o "$OUT_DIR/libxengine_sqlite3mc.so" \
  "$SRC" -lm -ldl -lpthread

echo "built=$OUT_DIR/libxengine_sqlite3mc.so"
sha256sum "$OUT_DIR/libxengine_sqlite3mc.so"
