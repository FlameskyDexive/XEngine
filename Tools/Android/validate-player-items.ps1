# Check a generated managed Android player with the installed Android workload.
# Evaluation only. No SDK provisioning, target execution, signing or device required.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Project,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Project).Path
$kinds = 'AndroidResource','AndroidAsset','AndroidNativeLibrary'
function Read-PlayerItems([string]$defaults) {
    $items = & $Dotnet msbuild $path -nologo -p:Configuration=Release "-p:EnableDefaultAndroidItems=$defaults" "-getItem:$($kinds -join ',')"
    if ($LASTEXITCODE -ne 0) { throw "Android project evaluation failed with EnableDefaultAndroidItems=$defaults" }
    $data = ($items -join [Environment]::NewLine) | ConvertFrom-Json
    foreach ($kind in $kinds) {
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($item in $data.Items.$kind) {
            if (!(Test-Path -LiteralPath $item.FullPath -PathType Leaf)) { throw "Missing $kind $($item.FullPath)" }
            if (!$seen.Add($item.FullPath)) { throw "Duplicate $kind $($item.FullPath) with EnableDefaultAndroidItems=$defaults" }
            "$kind $($item.FullPath)"
        }
    }
}
$defaults = @(Read-PlayerItems 'true' | Sort-Object)
$explicit = @(Read-PlayerItems 'false' | Sort-Object)
if (!$explicit.Count -or !($explicit -match '^AndroidResource ')) { throw 'Missing generated Android resources' }
$diff = Compare-Object -CaseSensitive $explicit $defaults
if ($diff) { throw "Android item mismatch with automatic SDK imports: $($diff[0].InputObject)" }
"PASS $($explicit.Count) unique Android items with and without implicit imports"