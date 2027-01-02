#!/usr/bin/env bash
set -euo pipefail

# Builds static libxengine_sqlite3mc.a for browser-wasm using Emscripten (emcc) for Phase 4 integration.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PKG_DIR="$(dirname "$SCRIPT_DIR")"
SRC="$SCRIPT_DIR/sqlite3mc/sqlite3mc_amalgamation.c"
OUT_DIR="$PKG_DIR/Plugins/Web"
TMP_DIR="$SCRIPT_DIR/artifacts/wasm"
mkdir -p "$OUT_DIR" "$TMP_DIR"

emcc -O2 -c "$SRC" -o "$TMP_DIR/sqlite3mc-wasm.o" \
  -DSQLITE3MC_TARGET_WASM=1 \
  -DSQLITE3MC_OMIT_AES_HARDWARE_SUPPORT \
  -DAEGIS_OMIT_AES_HARDWARE_SUPPORT \
  -DSQLITE_THREADSAFE=0 \
  -DSQLITE_ENABLE_FTS5 \
  -DSQLITE_ENABLE_RTREE \
  -DSQLITE_ENABLE_MATH_FUNCTIONS \
  -DSQLITE_ENABLE_COLUMN_METADATA=1 \
  -DSQLITE_DEFAULT_FOREIGN_KEYS=1 \
  -DSQLITE_DEFAULT_MEMSTATUS=0 \
  -DSQLITE_DQS=0 \
  -DCODEC_TYPE=CODEC_TYPE_CHACHA20

emar rcs "$OUT_DIR/libxengine_sqlite3mc.a" "$TMP_DIR/sqlite3mc-wasm.o"
echo "built=$OUT_DIR/libxengine_sqlite3mc.a"
