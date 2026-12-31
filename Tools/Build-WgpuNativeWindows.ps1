# Reproduce the Windows wgpu-native queue fix in a new scratch checkout.
# Run from a VS x64 developer shell with Rust 1.93, Cargo, Git and libclang.
[CmdletBinding()]
param(
    [string]$Workspace = (Join-Path ([IO.Path]::GetTempPath()) ("xengine-wgpu-" + [guid]::NewGuid().ToString('N'))),
    [switch]$OfflineCargo
)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$vendor=Join-Path $repo 'ThirdParty/wgpu-native'
$tag='v29.0.1.1'
$commit='6aed50955d934ac36049ba8d002034841633ae02'
$headers='673658bc2bd70ec39fc55ebe6bb0173cf6d0a603'
$patch=Join-Path $vendor 'queue-errors.patch'
$dst=[IO.Path]::GetFullPath($Workspace)
if((Test-Path -LiteralPath $dst) -or !(Test-Path -LiteralPath $patch -PathType Leaf)){throw 'Choose a new scratch checkout and verify the patch file.'}
foreach($tool in 'git','cargo','rustc','link.exe'){
    if(!(Get-Command -Name $tool -CommandType Application -ErrorAction SilentlyContinue)){throw "Missing $tool"}
}
function Invoke-WgpuGit([string[]]$Options) {
    & git @Options
    if($LASTEXITCODE){throw "git $($Options[0]) failed"}
}
Invoke-WgpuGit @('clone','--config','core.autocrlf=false','--no-tags','--depth','1','--branch',$tag,'https://github.com/gfx-rs/wgpu-native.git',$dst)
$prior=@{}
foreach($name in 'WGPU_NATIVE_VERSION','RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','BINDGEN_EXTRA_CLANG_ARGS'){
    $prior[$name]=[Environment]::GetEnvironmentVariable($name)
}
Push-Location -LiteralPath $dst
try {
    if((Invoke-WgpuGit @('rev-parse','HEAD')) -ne $commit){throw 'Upstream release tag changed'}
    Invoke-WgpuGit @('submodule','update','--init','--depth','1','ffi/webgpu-headers')
    if((Invoke-WgpuGit @('-C','ffi/webgpu-headers','rev-parse','HEAD')) -ne $headers){throw 'Header commit mismatch'}
    $header=[IO.File]::ReadAllText((Join-Path $dst 'ffi/webgpu-headers/webgpu.h'))
    $pinned=[IO.File]::ReadAllText((Join-Path $vendor 'include/webgpu/webgpu.h'))
    if($header.Replace([string][char]13,'') -cne $pinned.Replace([string][char]13,'')){throw 'Header differs from the engine ABI'}
    Invoke-WgpuGit @('apply','--check',$patch)
    Invoke-WgpuGit @('apply',$patch)
    $homeDir=if($env:CARGO_HOME){[IO.Path]::GetFullPath($env:CARGO_HOME)}else{Join-Path $HOME '.cargo'}
    $env:WGPU_NATIVE_VERSION=$tag
    $env:BINDGEN_EXTRA_CLANG_ARGS='--target=x86_64-pc-windows-msvc'
    $flags=@("--remap-path-prefix=$dst=wgpu-native","--remap-path-prefix=$homeDir=cargo",'-C','link-arg=/Brepro')
    $env:CARGO_ENCODED_RUSTFLAGS=$flags -join [char]31
    $buildArgs=@('build','--locked','--release','--lib','--target-dir',(Join-Path $dst 'target'))
    if($OfflineCargo){$buildArgs+='--offline'}
    & rustc -Vv
    & cargo @buildArgs
    if($LASTEXITCODE){throw 'Native build failed'}
    $dll=Join-Path $dst 'target/release/wgpu_native.dll'
    Get-FileHash -LiteralPath $dll -Algorithm SHA256
    Write-Host "Validate from the engine root with dotnet run --file Tools/validate_webgpu_native_loss.cs -- `"$dll`""
} finally {
    Pop-Location
    foreach($name in $prior.Keys){[Environment]::SetEnvironmentVariable($name,$prior[$name])}
}
