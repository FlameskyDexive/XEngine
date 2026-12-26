# Audio N9 HarmonyOS real-device build, deploy and acceptance runner.
#
# Requires the debug-signing material passwords from the DevEco session that
# previously produced signed HAPs on this machine (they are not committed to
# the repo). Everything else — OHAudio backend, acceptance scene, driver,
# build profile — is already in place.
#
# Usage (repository root, PowerShell):
#   $env:XENGINE_HARMONYOS_STORE_PASSWORD = "<DevEco encrypted store password>"
#   $env:XENGINE_HARMONYOS_KEY_PASSWORD   = "<DevEco encrypted key password>"
#   pwsh Tools/AudioAcceptance/run-n9-harmonyos.ps1
[CmdletBinding()]
param(
    [string]$StorePassword = $env:XENGINE_HARMONYOS_STORE_PASSWORD,
    [string]$KeyPassword = $env:XENGINE_HARMONYOS_KEY_PASSWORD,
    [string]$SigningDir = "$env:USERPROFILE\.ohos\config",
    [string]$Hdc = "$env:LOCALAPPDATA\OpenHarmony\Sdk\13\toolchains\hdc.exe"
)
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($StorePassword) -or [string]::IsNullOrWhiteSpace($KeyPassword)) {
    throw "Signing passwords missing. Set XENGINE_HARMONYOS_STORE_PASSWORD / XENGINE_HARMONYOS_KEY_PASSWORD (DevEco-encrypted values, >= 32 chars) or pass -StorePassword/-KeyPassword."
}

$repo = Resolve-Path (Join-Path $PSScriptRoot '../..')
$editor = Join-Path $repo "Build\Editor\Debug\net11.0\XEngine.Editor.exe"
$outDir = Join-Path $env:TEMP ("audio-hap-out-" + (Get-Date -Format 'HHmmss'))
$evidence = Join-Path $repo "docs/superpowers/evidence/audio"
New-Item -ItemType Directory -Force -Path $evidence | Out-Null

$env:XENGINE_HARMONYOS_SIGNING_DIR = $SigningDir
$env:XENGINE_HARMONYOS_STORE_PASSWORD = $StorePassword
$env:XENGINE_HARMONYOS_KEY_PASSWORD = $KeyPassword

Write-Output "build=begin"
& $editor --buildmode ZonezeroTestProject --platform xengine.harmonyos --build-profile HarmonyAudio `
    --output $outDir --build-and-run 2>&1 | Select-Object -Last 6 | Write-Output
if ($LASTEXITCODE -ne 0) { throw 'HarmonyOS build-and-run FAILED' }
Write-Output 'build=ok deployed'

# The acceptance driver runs ~14 s of stages after boot, then holds the result for 8 s.
Start-Sleep -Seconds 30

$hdc = $Hdc
& $hdc list targets | Write-Output

# Stage sequence metrics from hilog (the driver logs every check).
& $hdc shell "hilog -x | grep -E '\[AUDIO\]'" 2>&1 | Out-File -Encoding utf8 (Join-Path $evidence "runs/harmonyos-n0-device-hilog.txt")
Get-Content (Join-Path $evidence "runs/harmonyos-n0-device-hilog.txt") | Select-String 'check |report written|backend=' | Write-Output

# Screenshot of the acceptance screen (result banner may be visible within the hold window).
& $hdc shell "snapshot_display -f /data/local/tmp/audio-n9.jpeg" | Out-Null
& $hdc file recv /data/local/tmp/audio-n9.jpeg (Join-Path $evidence "2026-09-13-n9-device-screen.jpeg") | Out-Null
Write-Output 'screenshot captured'

# Pull the recordings + report from the app sandbox. The driver logs its outDir in
# the `[AUDIO] outDir=` line; default to the standard el2 files root.
$filesRoot = "/data/app/el2/100/base/com.example.myapplication/haps/entry/files"
foreach ($name in @('n0-00-floor.wav','n0-01-tone.wav','n0-02-fader.wav','n0-03-duck.wav','n0-device-report.json','n0-device-result.txt')) {
    & $hdc file recv "$filesRoot/$name" (Join-Path $evidence "runs/$name") 2>&1 | Out-Null
}
$result = Join-Path $evidence 'runs/n0-device-result.txt'
if (Test-Path $result) { Write-Output ("result=" + (Get-Content $result -Raw).Trim()) }
else { Write-Output 'result=<report not found — check hilog for the sandbox path and pull manually>' }
