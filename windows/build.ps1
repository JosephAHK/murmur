# Builds Murmur for Windows from source, without installing it.
#   powershell -ExecutionPolicy Bypass -File windows\build.ps1                 # release exe in windows\dist
#   powershell -ExecutionPolicy Bypass -File windows\build.ps1 -Debug -Run     # quick debug build, then run it
#   powershell -ExecutionPolicy Bypass -File windows\build.ps1 -Version 1.0.1  # stamp a version
#
# Needs only Windows 10/11 x64 and an internet connection: the .NET 10 SDK is installed for this user
# (no admin) if it isn't there. NuGet packages come from nuget.org (windows\nuget.config).
param([switch]$Debug, [switch]$Run, [string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $here 'app\Murmur.csproj'

# A dotnet that has a .NET 10 SDK (a runtime-only install can't build).
function Test-Sdk($exe) { $exe -and (Test-Path $exe) -and ((& $exe --list-sdks 2>$null) -match '^10\.') }
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not (Test-Sdk $dotnet)) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
if (-not (Test-Sdk $dotnet)) {
    Write-Host 'Installing the .NET 10 SDK for this user (about 250 MB, once)...'
    $s = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $s -UseBasicParsing
    & $s -Channel 10.0 -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet') -NoPath
    $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

if ($Debug) {
    & $dotnet build $proj -c Debug -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $exe = Join-Path $here 'app\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Murmur.exe'
} else {
    $out = Join-Path $here 'publish'
    & $dotnet publish $proj -c Release -o $out --self-contained true -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $dist = Join-Path $here 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    $exe = Join-Path $dist "Murmur-$Version-windows-x64.exe"
    Copy-Item (Join-Path $out 'Murmur.exe') $exe -Force
    $sha = [Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($exe)
    try { $hash = -join ($sha.ComputeHash($fs) | ForEach-Object { $_.ToString('x2') }) } finally { $fs.Dispose() }
    "$hash  $(Split-Path $exe -Leaf)" | Set-Content (Join-Path $dist "SHA256SUMS-windows-$Version.txt")
}
Write-Host "Built $exe"
if ($Run) { Start-Process $exe }
