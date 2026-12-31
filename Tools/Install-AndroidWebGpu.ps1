# Download pinned upstream wgpu-native binaries for the optional Android WebGPU profile.
[CmdletBinding()]
param(
    [ValidateSet('arm64-v8a','x86_64','armeabi-v7a','x86')][string[]]$Abi = @('arm64-v8a'),
    [string]$AndroidNdk = $env:ANDROID_NDK_ROOT
)
$ErrorActionPreference = 'Stop'
if (!$AndroidNdk) {
    $sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
    $AndroidNdk = Join-Path $sdk 'ndk/29.0.14206865'
}
$clang = Join-Path $AndroidNdk 'toolchains/llvm/prebuilt/windows-x86_64/bin/clang.exe'
if (!(Test-Path -LiteralPath $clang)) { throw "Android NDK clang missing at $clang" }
$version = 'v29.0.1.1'
$pins = @{
    'arm64-v8a' = @('aarch64','721741f1b05a20c1738166bedf7a5efb2ba4b382da689526d3fc33de22bdd573')
    'x86_64' = @('x86_64','ef16fc0644bf0e308a39ac4516742da8e22d8c201d3a542cc5baf533d272c491')
    'armeabi-v7a' = @('armv7','f9d76c77b3fda3f7121476884eb16ec067f7dada83276298a3cc8bf6a8403d60')
    'x86' = @('i686','593b94875bc4fcc1506ea0b6714dd12b96b7c852921caa63f45eb61517793312')
}
$base = Join-Path (Split-Path $PSScriptRoot -Parent) 'Build/wgpu'
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($target in $Abi) {
    $arch, $digest = $pins[$target]
    $directory = Join-Path $base $target
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $zipName = "wgpu-android-$arch-release.zip"
    $zipPath = Join-Path $base "$version-$zipName"
    if (!(Test-Path -LiteralPath $zipPath) -or (Get-FileHash -LiteralPath $zipPath).Hash -ne $digest) {
        Invoke-WebRequest -Uri "https://github.com/gfx-rs/wgpu-native/releases/download/$version/$zipName" -OutFile $zipPath -TimeoutSec 240
    }
    if ((Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash -ne $digest) {
        throw "SHA256 mismatch for $zipName"
    }
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        # The official .so has neither DT_SONAME nor a GNU build-id. Link its
        # static counterpart for XEngine's release checks and 16 KB page support.
        $lib = $archive.GetEntry('lib/libwgpu_native.a')
        if (!$lib) { throw "No static library for $target in $zipName" }
        $staticFile = Join-Path $directory 'libwgpu_native.a'
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($lib, $staticFile, $true)
        $exports = Join-Path $directory 'wgpu.exports'
        Set-Content -LiteralPath $exports -Value '{global: wgpu*; local: *;};' -Encoding ascii
        $triple = if ($arch -eq 'armv7') { 'armv7a-linux-androideabi24' } else { "$arch-linux-android24" }
        $outFile = Join-Path $directory 'libwgpu_native.so'
        & $clang "--target=$triple" -shared '-Wl,--build-id=sha1,-soname,libwgpu_native.so,-z,max-page-size=16384,--gc-sections,--no-undefined' "-Wl,--version-script=$exports" '-Wl,--whole-archive' $staticFile '-Wl,--no-whole-archive' -landroid -ldl -lm -llog -o "$outFile.tmp"
        if ($LASTEXITCODE) { throw "wgpu-native linking failed for $target" }
        Move-Item -LiteralPath "$outFile.tmp" -Destination $outFile -Force
        Write-Output "Installed wgpu-native $version for $target at $outFile"
    } finally { $archive.Dispose() }
}
