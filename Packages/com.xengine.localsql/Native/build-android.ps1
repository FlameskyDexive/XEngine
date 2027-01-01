# Cross-compiles libxengine_sqlite3mc.so for Android (arm64-v8a & armeabi-v7a) using Android NDK clang.
[CmdletBinding()]
param(
    [string]$NdkRoot = $env:ANDROID_NDK_HOME,
    [int]$ApiLevel = 24
)
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($NdkRoot) -or -not (Test-Path $NdkRoot)) {
    throw "Android NDK not found. Pass -NdkRoot or set ANDROID_NDK_HOME."
}

$nativeDir = $PSScriptRoot
$pkgDir = Split-Path -Parent $nativeDir
$src = Join-Path $nativeDir "sqlite3mc\sqlite3mc_amalgamation.c"
$hostTag = if ($IsWindows) { "windows-x86_64" } elseif ($IsMacOS) { "darwin-x86_64" } else { "linux-x86_64" }
$exeExt = if ($IsWindows) { ".cmd" } else { "" }
$binDir = Join-Path $NdkRoot "toolchains\llvm\prebuilt\$hostTag\bin"

$targets = @(
    @{ Abi = "arm64-v8a"; Compiler = "aarch64-linux-android$ApiLevel-clang$exeExt" },
    @{ Abi = "armeabi-v7a"; Compiler = "armv7a-linux-androideabi$ApiLevel-clang$exeExt" }
)

foreach ($t in $targets) {
    $cc = Join-Path $binDir $t.Compiler
    if (-not (Test-Path $cc)) { throw "Android compiler not found: $cc" }

    $outDir = Join-Path $pkgDir "Plugins\Android\$($t.Abi)"
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $outSo = Join-Path $outDir "libxengine_sqlite3mc.so"

    & $cc -O2 -fPIC -shared -fvisibility=hidden `
        "-DSQLITE_API=__attribute__((visibility(""default"")))" `
        -DSQLITE_THREADSAFE=2 `
        -DSQLITE_ENABLE_FTS5 `
        -DSQLITE_ENABLE_RTREE `
        -DSQLITE_ENABLE_MATH_FUNCTIONS `
        -DSQLITE_ENABLE_COLUMN_METADATA=1 `
        -DSQLITE_DEFAULT_FOREIGN_KEYS=1 `
        -DSQLITE_DEFAULT_MEMSTATUS=0 `
        -DSQLITE_DQS=0 `
        -DSQLITE_USE_URI=1 `
        -DSQLITE3MC_USE_OS_RNG=1 `
        -DCODEC_TYPE=CODEC_TYPE_CHACHA20 `
        "-Wl,--build-id=sha1" `
        "-Wl,-z,max-page-size=16384" `
        "-Wl,-soname,libxengine_sqlite3mc.so" `
        -o $outSo $src -lm -ldl -llog

    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outSo)) {
        throw "Android clang failed for $($t.Abi) with exit code $LASTEXITCODE"
    }
    $hash = (Get-FileHash $outSo -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Output "built=android-$($t.Abi) size=$((Get-Item $outSo).Length) sha256=$hash"
}
