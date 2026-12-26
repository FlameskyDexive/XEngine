# Builds the XHub Windows installer (Inno Setup) — XHub plan §5/§9 (N9).
# Usage: powershell -File build-xhub-installer.ps1 [-Version 0.1.4] [-Configuration Release]
# Publishes the win-x64 XHub payload, then compiles XHub.iss with ISCC.exe when available.
# The file association itself can also be registered per-user without the installer via
#   XHub.exe --register-file-association

param(
    [string]$Version = "",
    [string]$Configuration = "Release",
    [string]$IsccPath = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

if ([string]::IsNullOrWhiteSpace($Version)) {
    $project = [xml](Get-Content (Join-Path $repoRoot "XHub\XHub.csproj"))
    $Version = $project.Project.PropertyGroup.Version | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "0.1.0" }
}
$Version = ($Version -split '\+')[0]
Write-Host "XHub installer version: $Version"

Write-Host "== publishing XHub win-x64 ($Configuration) =="
$publishRoot = Join-Path $repoRoot "Build\Installer\xhub-publish"
$publishDir = Join-Path $publishRoot "XHub"
if (Test-Path $publishRoot) { Remove-Item $publishRoot -Recurse -Force }
dotnet publish (Join-Path $repoRoot "XHub\XHub.csproj") `
    -c $Configuration -r win-x64 --self-contained true `
    -o $publishDir /p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

Write-Host "== compiling installer =="
if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    $found = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($found) { $IsccPath = $found.Source }
    $isccCandidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )
    foreach ($candidate in $isccCandidates) {
        if (-not $IsccPath -and (Test-Path $candidate)) { $IsccPath = $candidate }
    }
}
if ([string]::IsNullOrWhiteSpace($IsccPath) -or -not (Test-Path $IsccPath)) {
    Write-Warning "ISCC.exe not found - install Inno Setup 6 to compile the installer."
    Write-Warning "The published payload is ready at $publishDir"
    exit 1
}

& $IsccPath (Join-Path $PSScriptRoot "XHub.iss") /DVersion=$Version /DSourceDir=$publishRoot
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
Write-Host "== done: $(Join-Path $repoRoot 'Build\Installer') =="
