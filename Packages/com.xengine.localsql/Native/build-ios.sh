#!/usr/bin/env bash
set -euo pipefail

# Builds static libxengine_sqlite3mc.a for iOS device (arm64) and simulator (arm64) via Xcode clang.
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PKG_DIR="$(dirname "$SCRIPT_DIR")"
SRC="$SCRIPT_DIR/sqlite3mc/sqlite3mc_amalgamation.c"
OUT_DIR="$PKG_DIR/Plugins/iOS"
TMP_DIR="$SCRIPT_DIR/artifacts/ios"
mkdir -p "$OUT_DIR" "$TMP_DIR"

COMMON_FLAGS=(
  -O2 -fPIC -fvisibility=hidden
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
)

IOS_SDK="$(xcrun --sdk iphoneos --show-sdk-path)"
SIM_SDK="$(xcrun --sdk iphonesimulator --show-sdk-path)"

xcrun --sdk iphoneos clang -isysroot "$IOS_SDK" -arch arm64 -mios-version-min=15.0 \
  "${COMMON_FLAGS[@]}" -c "$SRC" -o "$TMP_DIR/sqlite3mc-ios-arm64.o"
xcrun --sdk iphoneos libtool -static -o "$OUT_DIR/libxengine_sqlite3mc.a" "$TMP_DIR/sqlite3mc-ios-arm64.o"

mkdir -p "$OUT_DIR/Simulator"
xcrun --sdk iphonesimulator clang -isysroot "$SIM_SDK" -arch arm64 -mios-simulator-version-min=15.0 \
  "${COMMON_FLAGS[@]}" -c "$SRC" -o "$TMP_DIR/sqlite3mc-sim-arm64.o"
xcrun --sdk iphonesimulator libtool -static -o "$OUT_DIR/Simulator/libxengine_sqlite3mc.a" "$TMP_DIR/sqlite3mc-sim-arm64.o"

echo "built=$OUT_DIR/libxengine_sqlite3mc.a"
echo "built=$OUT_DIR/Simulator/libxengine_sqlite3mc.a"
