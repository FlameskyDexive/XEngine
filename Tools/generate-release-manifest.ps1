# Generates xengine-release.json — the manifest asset XHub consumes from every editor
# release (XHub plan §5, ReleaseManifest.cs). Versions come from the editor csproj (the
# single version source); sizes/sha256 are computed from the actual zip files in
# -ArtifactsDir so the manifest can never drift from the uploaded payloads.
#
# Usage:
#   powershell -File generate-release-manifest.ps1 -Tag v1.0.0a1 -ArtifactsDir ./artifacts
#
# Requires the five RID zips named XEngine-<Tag>-<rid>.zip to exist in -ArtifactsDir;
# a missing zip fails the script (a release whose manifest lacks the current machine's
# RID is invisible to XHub, which is worse than a failed release job).
#
# Output: <ArtifactsDir>/xengine-release.json (upload it as a release asset, exact name).

param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$ArtifactsDir,
    [string]$EditorCsproj = "",
    [string]$OutputFile = "",
    [string]$DownloadBaseUrl = "https://github.com/FlameskyDexive/XEngine/releases/download",
    [string]$ReleasesBaseUrl = "https://github.com/FlameskyDexive/XEngine/releases"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($EditorCsproj)) {
    $EditorCsproj = Join-Path $repoRoot "XEngine.Editor\XEngine.Editor.csproj"
}
if ([string]::IsNullOrWhiteSpace($OutputFile)) {
    $OutputFile = Join-Path $ArtifactsDir "xengine-release.json"
}
if (-not (Test-Path $ArtifactsDir)) { throw "Artifacts dir not found: $ArtifactsDir" }

# Same csproj read as build-installer.ps1: canonical Version (1.0.0-a1) + display
# InformationalVersion (V1.0.0a1).
$project = [xml](Get-Content $EditorCsproj)
$canonicalVersion = ($project.Project.PropertyGroup.Version | Select-Object -First 1)
$displayVersion = ($project.Project.PropertyGroup.InformationalVersion | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($canonicalVersion)) { throw "No <Version> in $EditorCsproj" }
if ([string]::IsNullOrWhiteSpace($displayVersion)) { throw "No <InformationalVersion> in $EditorCsproj" }

# §4.2: channel derives from the version stage: -aN/-bN = preview, -fN (final) and bare X.Y.Z = stable.
$channel = if ($canonicalVersion -match '-[fF][1-9][0-9]*$') { "stable" } elseif ($canonicalVersion -match '-') { "preview" } else { "stable" }

# HubProtocol.CurrentVersion in XHub/Services/HubProtocol.cs. Kept literal here so the
# release pipeline does not depend on building XHub; bump both together.
$minHubProtocol = 1

$rids = @("win-x64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64")
$ridEntries = [ordered]@{}
foreach ($rid in $rids) {
    $zipName = "XEngine-$Tag-$rid.zip"
    $zipPath = Join-Path $ArtifactsDir $zipName
    if (-not (Test-Path $zipPath)) { throw "Missing RID zip: $zipPath" }
    $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $ridEntries[$rid] = [ordered]@{
        url    = "$DownloadBaseUrl/$Tag/$zipName"
        size   = (Get-Item $zipPath).Length
        sha256 = $hash
    }
}

$manifest = [ordered]@{
    schemaVersion    = 1
    canonicalVersion = $canonicalVersion
    displayVersion   = $displayVersion
    channel          = $channel
    publishedAt      = (Get-Date).ToUniversalTime().ToString("o")
    rids             = $ridEntries
    # Layout check target inside the extracted payload. The zips wrap everything in an
    # "XEngine/" folder (see release.yml Zip step), so the editor sits one level down.
    # Single field shared by all RIDs; XHub v1 is Windows-only — revisit per-RID paths
    # if the hub ships for macOS (whose editor lives in XEngine.app/Contents/MacOS).
    editorPath       = "XEngine/XEngine.Editor.exe"
    editorPaths      = [ordered]@{
        "win-x64"     = "XEngine/XEngine.Editor.exe"
        "linux-x64"   = "XEngine/XEngine.Editor"
        "linux-arm64" = "XEngine/XEngine.Editor"
        "osx-x64"     = "XEngine.app/Contents/MacOS/XEngine.Editor"
        "osx-arm64"   = "XEngine.app/Contents/MacOS/XEngine.Editor"
    }
    minHubProtocol   = $minHubProtocol
    notesUrl         = "$ReleasesBaseUrl/tag/$Tag"
}

$json = $manifest | ConvertTo-Json -Depth 5
# XHub deserializes publishedAt via System.Text.Json; ConvertTo-Json may render it as a
# plain string already, but force-clean any date envelope just in case of future edits.
[System.IO.File]::WriteAllText($OutputFile, $json + [Environment]::NewLine)
Write-Host "Manifest written: $OutputFile"
Write-Host $json
