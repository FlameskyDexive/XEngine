# Builds Native xengine_sqlite3mc.dll (Windows x64) with MSVC cl.exe.
# Static CRT (/MT) avoids requiring an external VC++ redistributable in players.
[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"

$nativeDir = $PSScriptRoot
$pkgDir = Split-Path -Parent $nativeDir
$src = Join-Path $nativeDir "sqlite3mc\sqlite3mc_amalgamation.c"
if (-not (Test-Path $src)) { throw "Missing amalgamation source: $src" }

$artifacts = Join-Path $nativeDir "artifacts\windows-x64"
$objDir = Join-Path $artifacts "obj"
$pluginDir = Join-Path $pkgDir "Plugins\Windows\x64"
New-Item -ItemType Directory -Force -Path $objDir, $pluginDir | Out-Null

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vcvars = $null
if (Test-Path $vswhere) {
    $vsInstall = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
    if ($vsInstall) {
        $candidate = Join-Path $vsInstall "VC\Auxiliary\Build\vcvars64.bat"
        if (Test-Path $candidate) { $vcvars = $candidate }
    }
}
if (-not $vcvars) {
    $vcvars = @(
        "C:\Program Files\Microsoft Visual Studio\18\Enterprise\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $vcvars) { throw "vcvars64.bat not found; install Visual Studio C++ x64 build tools." }

$optFlag = if ($Configuration -eq "Debug") { "/Od /Zi" } else { "/O2" }
$srcFwd = $src -replace '\\', '/'
$outDllFwd = (Join-Path $artifacts "xengine_sqlite3mc.dll") -replace '\\', '/'
$objFwd = $objDir -replace '\\', '/'
$impLibFwd = (Join-Path $objDir "xengine_sqlite3mc.lib") -replace '\\', '/'

$clLine = "cl /nologo /utf-8 $optFlag /MT /W1 /D_CRT_SECURE_NO_WARNINGS" +
    " /DSQLITE_API=__declspec(dllexport)" +
    " /DSQLITE_THREADSAFE=2" +
    " /DSQLITE_ENABLE_FTS5" +
    " /DSQLITE_ENABLE_RTREE" +
    " /DSQLITE_ENABLE_MATH_FUNCTIONS" +
    " /DSQLITE_ENABLE_COLUMN_METADATA=1" +
    " /DSQLITE_DEFAULT_FOREIGN_KEYS=1" +
    " /DSQLITE_DEFAULT_MEMSTATUS=0" +
    " /DSQLITE_DQS=0" +
    " /DSQLITE_USE_URI=1" +
    " /DSQLITE3MC_USE_OS_RNG=1" +
    " /DCODEC_TYPE=CODEC_TYPE_CHACHA20" +
    " /LD `"$srcFwd`" /Fe:`"$outDllFwd`" /Fo:`"$objFwd/`"" +
    " /link advapi32.lib bcrypt.lib /IMPLIB:`"$impLibFwd`""

$cmdFile = Join-Path $artifacts "build-cl.cmd"
@("@echo off", "call `"$vcvars`" >nul", $clLine) | Set-Content -Encoding ascii $cmdFile

$output = cmd /c "`"$cmdFile`" 2>&1" | Out-String
$output | Set-Content -Encoding utf8 (Join-Path $artifacts "build.log")
$dll = Join-Path $artifacts "xengine_sqlite3mc.dll"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $dll)) {
    Write-Host $output
    throw "MSVC cl.exe build failed with exit code $LASTEXITCODE"
}

Copy-Item -Path $dll -Destination (Join-Path $pluginDir "xengine_sqlite3mc.dll") -Force
$hash = (Get-FileHash $dll -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output "built=$pluginDir\xengine_sqlite3mc.dll"
Write-Output "size=$((Get-Item $dll).Length)"
Write-Output "sha256=$hash"
