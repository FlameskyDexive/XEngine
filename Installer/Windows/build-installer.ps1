# Builds the XEngine Windows installer (XEngineSetup-<version>-win-x64.exe):
#   1. dotnet publish the win-x64 self-contained layout (identical to release.yml's zip layout:
#      XEngine/ + XEngine/tools/ + XEngine/harness/skills/)
#   2. compile Installer/Windows/XEngine.iss with Inno Setup (ISCC)
#
# Usage:
#   powershell -File build-installer.ps1                          # version from XEngine.Editor.csproj
#   powershell -File build-installer.ps1 -Version 1.2.3           # explicit version
#   powershell -File build-installer.ps1 -SkipPublish             # reuse existing publish output
#
# ISCC lookup order: -IsccPath, PATH, %LOCALAPPDATA%\Programs\Inno Setup 6, Program Files (x86).
param(
    [string]$Version = "",
    [string]$Configuration = "Release",
    [string]$IsccPath = "",
    [string]$DotnetVersion = "",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishRoot = Join-Path $repoRoot "Build\Installer\publish"
$installRoot = Join-Path $publishRoot "XEngine"
$outputDir = Join-Path $repoRoot "Build\Installer"

if ([string]::IsNullOrWhiteSpace($Version)) {
    # Mirror ProjectLauncher/EditorApplication: informational version without build metadata.
    $project = [xml](Get-Content (Join-Path $repoRoot "XEngine.Editor\XEngine.Editor.csproj"))
    $Version = $project.Project.PropertyGroup.Version | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "1.0.0" }
}
$Version = ($Version -split '\+')[0]
Write-Host "XEngine installer version: $Version"

# ---------------------------------------------------------------------------
# 1. Publish the win-x64 layout (same commands as .github/workflows/release.yml)
# ---------------------------------------------------------------------------
if (-not $SkipPublish) {
    if (Test-Path $publishRoot) { Remove-Item $publishRoot -Recurse -Force }

    dotnet publish (Join-Path $repoRoot "XEngine.Editor\XEngine.Editor.csproj") `
        --configuration $Configuration --runtime win-x64 --self-contained true `
        --output $installRoot
    if ($LASTEXITCODE -ne 0) { throw "editor publish failed (exit $LASTEXITCODE)" }

    dotnet publish (Join-Path $repoRoot "Tools\XEngine.Ai.Host\XEngine.Ai.Host.csproj") `
        --configuration $Configuration --runtime win-x64 --self-contained true `
        --output (Join-Path $installRoot "tools")
    if ($LASTEXITCODE -ne 0) { throw "xengine-cli publish failed (exit $LASTEXITCODE)" }

    # Harness skills pruned to the user-edition manifest (EngineLocator's shipped layout).
    $skillsDest = Join-Path $installRoot "harness\skills"
    New-Item -ItemType Directory -Force -Path $skillsDest | Out-Null
    $manifest = Join-Path $repoRoot "Tools\XEngine.Ai.Harness\Templates\skills.manifest"
    foreach ($line in (Get-Content $manifest)) {
        $skill = $line.Trim()
        if ($skill.Length -eq 0 -or $skill.StartsWith("#")) { continue }
        $source = Join-Path $repoRoot "cli\skills\$skill"
        if (Test-Path $source) {
            Copy-Item $source (Join-Path $skillsDest $skill) -Recurse -Force
        } else {
            Write-Warning "skills.manifest entry '$skill' has no cli/skills folder; skipped"
        }
    }

    # Harness workflow packs pruned to the user-edition packs manifest (EngineLocator's shipped layout).
    $packsDest = Join-Path $installRoot "harness\packs"
    New-Item -ItemType Directory -Force -Path $packsDest | Out-Null
    $packsManifest = Join-Path $repoRoot "Tools\XEngine.Ai.Harness\Templates\packs.manifest"
    if (Test-Path $packsManifest) {
        foreach ($line in (Get-Content $packsManifest)) {
            $pack = $line.Trim()
            if ($pack.Length -eq 0 -or $pack.StartsWith("#")) { continue }
            $source = Join-Path $repoRoot "cli\packs\$pack"
            if (Test-Path $source) {
                Copy-Item $source (Join-Path $packsDest $pack) -Recurse -Force
            } else {
                Write-Warning "packs.manifest entry '$pack' has no cli/packs folder; skipped"
            }
        }
    }

    # Bundle the verified .NET 11 SDK (matches .github/workflows/release.yml layout).
    $dotnetVersion = if ([string]::IsNullOrWhiteSpace($DotnetVersion)) { (& dotnet --version).Trim() } else { $DotnetVersion.Trim() }
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($dotnetVersion)) {
        throw "could not determine dotnet SDK version for staging"
    }
    $pyCmd = if (Get-Command "py" -ErrorAction SilentlyContinue) { "py" } elseif (Get-Command "python3" -ErrorAction SilentlyContinue) { "python3" } else { "python" }
    $pythonArgs = @()
    if ($pyCmd -eq "py") { $pythonArgs += "-3" }
    & $pyCmd @pythonArgs (Join-Path $repoRoot "Tools\stage_dotnet_sdk.py") --rid win-x64 --version $dotnetVersion --destination (Join-Path $installRoot "dotnet")
    if ($LASTEXITCODE -ne 0) { throw "dotnet SDK staging failed (exit $LASTEXITCODE)" }

    & $pyCmd @pythonArgs (Join-Path $repoRoot "Tools\stage_desktop_runtime.py") --rid win-x64 --destination (Join-Path $installRoot "payloads\desktop")
    if ($LASTEXITCODE -ne 0) { throw "Desktop Runtime staging failed (exit $LASTEXITCODE)" }

    # Prebuilt Android Runtime payloads so installed editors can export Android projects and build
    # APKs without an engine source checkout (mirrors release.yml).
    foreach ($arid in @("android-arm64", "android-x64")) {
        $payloadOut = Join-Path $installRoot "payloads\android\$arid"
        $payloadObj = Join-Path $repoRoot "Build\Installer\obj-android-payload\$arid\"
        New-Item -ItemType Directory -Force -Path $payloadOut | Out-Null
        dotnet build (Join-Path $repoRoot "XEngine.Runtime\XEngine.Runtime.csproj") `
            --configuration $Configuration --runtime $arid `
            "-p:IsAndroidTarget=true" `
            "-p:CopyLocalLockFileAssemblies=true" `
            "-p:AndroidIntermediateRoot=$payloadObj" `
            --output $payloadOut --nologo -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "Android Runtime payload build failed for $arid (exit $LASTEXITCODE)" }
        $leftoverObj = Join-Path $payloadOut ".obj"
        if (Test-Path $leftoverObj) { Remove-Item $leftoverObj -Recurse -Force }
    }
}

if (-not (Test-Path (Join-Path $installRoot "XEngine.Editor.exe"))) {
    throw "publish output not found at '$installRoot' (run without -SkipPublish first)"
}

# ---------------------------------------------------------------------------
# 2. Compile the installer
# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($IsccPath)) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        "$env:ProgramFiles(x86)\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )
    $found = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($found) { $IsccPath = $found.Source }
    foreach ($candidate in $candidates) {
        if (-not $IsccPath -and (Test-Path $candidate)) { $IsccPath = $candidate }
    }
}
if ([string]::IsNullOrWhiteSpace($IsccPath) -or -not (Test-Path $IsccPath)) {
    throw "Inno Setup compiler (ISCC.exe) not found. Install Inno Setup 6 " +
        "(winget install JRSoftware.InnoSetup) or pass -IsccPath."
}

$setup = Join-Path $outputDir "XEngineSetup-$Version-win-x64.exe"
Write-Host "Compiling $setup with $IsccPath"
& $IsccPath `
    "/DVersion=$Version" `
    "/DSourceDir=$publishRoot" `
    "/DOutputDir=$outputDir" `
    (Join-Path $PSScriptRoot "XEngine.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed (exit $LASTEXITCODE)" }

if (-not (Test-Path $setup)) { throw "expected setup exe not produced at '$setup'" }
$sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Done: $setup ($sizeMb MB)"
