#!/usr/bin/env bash
set -euo pipefail

# Builds universal (arm64 + x86_64) libxengine_sqlite3mc.dylib for macOS.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PKG_DIR="$(dirname "$SCRIPT_DIR")"
SRC="$SCRIPT_DIR/sqlite3mc/sqlite3mc_amalgamation.c"
OUT_DIR="$PKG_DIR/Plugins/macOS"
TMP_DIR="$SCRIPT_DIR/artifacts/macos"
mkdir -p "$OUT_DIR" "$TMP_DIR"

COMMON_FLAGS=(
  -O2 -fPIC -dynamiclib -fvisibility=hidden
  -mmacosx-version-min=11.0
  -DSQLITE_API='__attribute__((visibility("default")))'
  -DSQLITE_THREADSAFE=2
  -DSQLITE_ENABLE_FTS5
  -DSQLITE_ENABLE_RTREE
  -DSQLITE_ENABLE_MATH_FUNCTIONS
  -DSQLITE_ENABLE_COLUMN_METADATA=1
  -DSQLITE_DEFAULT_FOREIGN_KEYS=1
  -DSQLITE_DEFAULT_MEMSTATUS=0
  -DSQLITE_DQS=0
  -DSQLITE_USE_URI=1
  -DSQLITE3MC_USE_OS_RNG=1
  -DCODEC_TYPE=CODEC_TYPE_CHACHA20
  -install_name @rpath/libxengine_sqlite3mc.dylib
)

clang -arch arm64 "${COMMON_FLAGS[@]}" -o "$TMP_DIR/libxengine_sqlite3mc-arm64.dylib" "$SRC" -lm
clang -arch x86_64 "${COMMON_FLAGS[@]}" -o "$TMP_DIR/libxengine_sqlite3mc-x86_64.dylib" "$SRC" -lm
lipo -create -output "$OUT_DIR/libxengine_sqlite3mc.dylib" \
  "$TMP_DIR/libxengine_sqlite3mc-arm64.dylib" \
  "$TMP_DIR/libxengine_sqlite3mc-x86_64.dylib"

echo "built=$OUT_DIR/libxengine_sqlite3mc.dylib"
shasum -a 256 "$OUT_DIR/libxengine_sqlite3mc.dylib"
