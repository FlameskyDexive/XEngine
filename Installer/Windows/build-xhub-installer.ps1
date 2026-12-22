# Builds the XHub Windows installer (Inno Setup) — XHub plan §5/§9 (N9).
# Usage: powershell -File build-xhub-installer.ps1 [-Version 0.1.1] [-Configuration Release]
# Publishes the win-x64 XHub payload, then compiles XHub.iss with ISCC.exe when available.
# The file association itself can also be registered per-user without the installer via
#   XHub.exe --register-file-association

param(
    [string]$Version = "0.1.1",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

Write-Host "== publishing XHub win-x64 ($Configuration) =="
$publishRoot = Join-Path $repoRoot "Build\Installer\xhub-publish"
$publishDir = Join-Path $publishRoot "XHub"
dotnet publish (Join-Path $repoRoot "XHub\XHub.csproj") `
    -c $Configuration -r win-x64 --self-contained true `
    -o $publishDir /p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

Write-Host "== compiling installer =="
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Warning "ISCC.exe not found - install Inno Setup 6 to compile the installer."
    Write-Warning "The published payload is ready at $publishDir"
    exit 1
}

& $iscc (Join-Path $PSScriptRoot "XHub.iss") /DVersion=$Version /DSourceDir=$publishRoot
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
Write-Host "== done: $(Join-Path $repoRoot 'Build\Installer') =="
