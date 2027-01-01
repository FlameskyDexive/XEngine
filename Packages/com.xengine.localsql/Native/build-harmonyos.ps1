# Cross-compiles libxengine_sqlite3mc.so for HarmonyOS (arm64-v8a & x86_64) using ohos-sdk clang.
[CmdletBinding()]
param(
    [string]$NdkRoot = $(Join-Path $env:LOCALAPPDATA "XEngine\PlatformSDKs\harmonyos\ohos-sdk\native")
)
$ErrorActionPreference = "Stop"

$nativeDir = $PSScriptRoot
$pkgDir = Split-Path -Parent $nativeDir
$src = Join-Path $nativeDir "sqlite3mc\sqlite3mc_amalgamation.c"
$compat = Join-Path $nativeDir "ohos_compat.h"
$clang = Join-Path $NdkRoot "llvm\bin\clang.exe"
$sysroot = Join-Path $NdkRoot "sysroot"

if (-not (Test-Path $src)) { throw "Missing amalgamation source: $src" }
if (-not (Test-Path $clang)) { throw "ohos-sdk clang not found: $clang" }

$targets = @(
    @{ Abi = "arm64"; Triple = "aarch64-linux-ohos" },
    @{ Abi = "x86_64"; Triple = "x86_64-linux-ohos" }
)

foreach ($t in $targets) {
    $outDir = Join-Path $nativeDir "artifacts\harmonyos-$($t.Abi)"
    $pluginDir = Join-Path $pkgDir "Plugins\HarmonyOS\$($t.Abi)"
    New-Item -ItemType Directory -Force -Path $outDir, $pluginDir | Out-Null
    $outSo = Join-Path $outDir "libxengine_sqlite3mc.so"

    $clangArgs = @(
        "--target=$($t.Triple)",
        "--sysroot=$sysroot",
        "-O2", "-fPIC", "-shared", "-fvisibility=hidden",
        "-include", $compat,
        "-DSQLITE_API=__attribute__((visibility(""default"")))",
        "-DSQLITE_THREADSAFE=2",
        "-DSQLITE_ENABLE_FTS5",
        "-DSQLITE_ENABLE_RTREE",
        "-DSQLITE_ENABLE_MATH_FUNCTIONS",
        "-DSQLITE_ENABLE_COLUMN_METADATA=1",
        "-DSQLITE_DEFAULT_FOREIGN_KEYS=1",
        "-DSQLITE_DEFAULT_MEMSTATUS=0",
        "-DSQLITE_DQS=0",
        "-DSQLITE_USE_URI=1",
        "-DSQLITE3MC_OMIT_AES_HARDWARE_SUPPORT",
        "-DAEGIS_OMIT_AES_HARDWARE_SUPPORT",
        "-DSQLITE3MC_USE_OS_RNG=1",
        "-DCODEC_TYPE=CODEC_TYPE_CHACHA20",
        "-Wl,--build-id=sha1",
        "-Wl,-soname,libxengine_sqlite3mc.so",
        "-o", $outSo,
        $src,
        "-lm", "-ldl", "-lpthread"
    )

    & $clang @clangArgs
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outSo)) {
        throw "ohos clang failed for $($t.Abi) with exit code $LASTEXITCODE"
    }

    Copy-Item -Path $outSo -Destination (Join-Path $pluginDir "libxengine_sqlite3mc.so") -Force
    $hash = (Get-FileHash $outSo -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Output "built=harmonyos-$($t.Abi) size=$((Get-Item $outSo).Length) sha256=$hash"
}
