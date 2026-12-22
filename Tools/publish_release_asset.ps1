<#
.SYNOPSIS
Uploads a release asset without allowing content replacement.

If an asset with the same name already exists, the local size and SHA-256 must
match exactly.  A matching asset is treated as an idempotent retry; a mismatch
fails the job instead of using gh's --clobber behavior.
#>
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$AssetPath,
    [string]$AssetName = "",
    [string]$Repository = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Repository)) {
    $Repository = $env:GH_REPO
}
if ([string]::IsNullOrWhiteSpace($Repository)) {
    throw "Repository is required (pass -Repository or set GH_REPO)."
}

$resolvedPath = (Resolve-Path -LiteralPath $AssetPath).Path
if ([string]::IsNullOrWhiteSpace($AssetName)) {
    $AssetName = [System.IO.Path]::GetFileName($resolvedPath)
}
if ([string]::IsNullOrWhiteSpace($AssetName)) {
    throw "AssetName is empty."
}

$localFile = Get-Item -LiteralPath $resolvedPath
$localHash = (Get-FileHash -LiteralPath $resolvedPath -Algorithm SHA256).Hash.ToLowerInvariant()
$releaseJson = & gh api "repos/$Repository/releases/tags/$Tag" --header "Accept: application/vnd.github+json"
if ($LASTEXITCODE -ne 0) {
    throw "Release '$Tag' was not found in '$Repository'; create the release before uploading assets."
}
$release = $releaseJson | ConvertFrom-Json
$asset = @($release.assets | Where-Object { $_.name -eq $AssetName }) | Select-Object -First 1

if ($null -ne $asset) {
    $remoteHash = ""
    if ($asset.digest -is [string] -and $asset.digest -match '^sha256:([0-9a-fA-F]{64})$') {
        $remoteHash = $Matches[1].ToLowerInvariant()
    }

    if ([string]::IsNullOrWhiteSpace($remoteHash)) {
        $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("xengine-release-asset-" + [guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $tempRoot | Out-Null
        try {
            & gh release download $Tag --repo $Repository --pattern $AssetName --dir $tempRoot
            if ($LASTEXITCODE -ne 0) { throw "Could not download existing asset '$AssetName' for immutable comparison." }
            $downloaded = Join-Path $tempRoot $AssetName
            if (-not (Test-Path -LiteralPath $downloaded)) { throw "Downloaded asset '$AssetName' was not found." }
            $remoteHash = (Get-FileHash -LiteralPath $downloaded -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        finally {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    $remoteSize = [int64]$asset.size
    if ($remoteSize -eq $localFile.Length -and $remoteHash -eq $localHash) {
        Write-Host "Asset '$AssetName' already matches release '$Tag'; skipping upload."
        exit 0
    }
    throw "Immutable asset mismatch for '$AssetName' in release '$Tag'. Existing size/hash: $remoteSize/$remoteHash; local size/hash: $($localFile.Length)/$localHash."
}

& gh release upload $Tag $resolvedPath --repo $Repository
if ($LASTEXITCODE -ne 0) {
    throw "Failed to upload new asset '$AssetName' to release '$Tag'."
}
Write-Host "Uploaded new asset '$AssetName' to release '$Tag'."
