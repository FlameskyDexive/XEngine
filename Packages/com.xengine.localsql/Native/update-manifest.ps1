# Refreshes Native/native-manifest.json SHA-256 digests for all built plugin binaries present under Plugins/.
[CmdletBinding()]
param()
$ErrorActionPreference = "Stop"

$nativeDir = $PSScriptRoot
$pkgDir = Split-Path -Parent $nativeDir
$manifestPath = Join-Path $nativeDir "native-manifest.json"
$srcPath = Join-Path $nativeDir "sqlite3mc\sqlite3mc_amalgamation.c"

$known = @(
    @{ Key = "windows-x64"; Library = "Plugins/Windows/x64/xengine_sqlite3mc.dll"; Abi = "x64"; Source = "Native/build-windows.ps1 (MSVC /MT /O2)" },
    @{ Key = "harmonyos-arm64"; Library = "Plugins/HarmonyOS/arm64/libxengine_sqlite3mc.so"; Abi = "arm64-v8a"; Source = "Native/build-harmonyos.ps1 (ohos-sdk clang)" },
    @{ Key = "harmonyos-x86_64"; Library = "Plugins/HarmonyOS/x86_64/libxengine_sqlite3mc.so"; Abi = "x86_64"; Source = "Native/build-harmonyos.ps1 (ohos-sdk clang)" },
    @{ Key = "linux-x64"; Library = "Plugins/Linux/x64/libxengine_sqlite3mc.so"; Abi = "x64"; Source = "Native/build-linux.sh" },
    @{ Key = "linux-arm64"; Library = "Plugins/Linux/arm64/libxengine_sqlite3mc.so"; Abi = "arm64"; Source = "Native/build-linux.sh" },
    @{ Key = "macos-universal"; Library = "Plugins/macOS/libxengine_sqlite3mc.dylib"; Abi = "universal"; Source = "Native/build-macos.sh" },
    @{ Key = "android-arm64"; Library = "Plugins/Android/arm64-v8a/libxengine_sqlite3mc.so"; Abi = "arm64-v8a"; Source = "Native/build-android.ps1" },
    @{ Key = "android-armv7"; Library = "Plugins/Android/armeabi-v7a/libxengine_sqlite3mc.so"; Abi = "armeabi-v7a"; Source = "Native/build-android.ps1" },
    @{ Key = "ios-arm64"; Library = "Plugins/iOS/libxengine_sqlite3mc.a"; Abi = "arm64"; Source = "Native/build-ios.sh" }
)

$platforms = [ordered]@{}
foreach ($item in $known) {
    $full = Join-Path $pkgDir ($item.Library -replace '/', '\')
    if (Test-Path $full) {
        $sha = (Get-FileHash $full -Algorithm SHA256).Hash.ToLowerInvariant()
        $platforms[$item.Key] = [ordered]@{
            library = $item.Library
            abi = $item.Abi
            sha256 = $sha
            size = (Get-Item $full).Length
            source = $item.Source
            buildId = $sha.Substring(0, 16)
        }
    }
}

$manifest = [ordered]@{
    schema = "xengine.localsql.native.manifest.v1"
    sqlite3mcVersion = "2.8.0"
    sqliteVersion = "3.54.1"
    amalgamationSha256 = (Get-FileHash $srcPath -Algorithm SHA256).Hash.ToLowerInvariant()
    defaultCipher = "chacha20"
    compileFlags = @(
        "SQLITE_THREADSAFE=2",
        "SQLITE_ENABLE_FTS5",
        "SQLITE_ENABLE_RTREE",
        "SQLITE_ENABLE_MATH_FUNCTIONS",
        "SQLITE_ENABLE_COLUMN_METADATA=1",
        "SQLITE_DEFAULT_FOREIGN_KEYS=1",
        "SQLITE_DEFAULT_MEMSTATUS=0",
        "SQLITE_DQS=0",
        "SQLITE_USE_URI=1",
        "SQLITE3MC_USE_OS_RNG=1",
        "CODEC_TYPE=CODEC_TYPE_CHACHA20"
    )
    platforms = $platforms
}

$manifest | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8 $manifestPath
Write-Output "updated=$manifestPath entries=$($platforms.Count)"
