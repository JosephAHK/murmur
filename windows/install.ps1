# Builds Murmur for Windows as a single self-contained .exe and installs it for the current user.
#   powershell -ExecutionPolicy Bypass -File windows\install.ps1
# Installs to %LOCALAPPDATA%\Programs\Murmur, adds Start menu and desktop shortcuts and starts it at login.
# Speech models are installed from inside the app (one click), into %LOCALAPPDATA%\Murmur.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Murmur'

# Use a dotnet that actually has an SDK (a runtime-only install can't build).
function Test-Sdk($exe) { $exe -and (Test-Path $exe) -and (& $exe --list-sdks 2>$null) }
$localDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not (Test-Sdk $dotnet)) { $dotnet = $localDotnet }
if (-not (Test-Sdk $dotnet)) {
    Write-Host 'Installing the .NET SDK (user-local)...'
    $s = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $s
    & $s -Channel 10.0 -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
    $dotnet = $localDotnet
}

$out = Join-Path $here 'publish'
& $dotnet publish (Join-Path $here 'app\Murmur.csproj') -c Release -o $out `
    --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }

Get-Process Murmur -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $out 'Murmur.exe') $dest -Force
$exe = Join-Path $dest 'Murmur.exe'

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Murmur.lnk'
$sh = New-Object -ComObject WScript.Shell
$sc = $sh.CreateShortcut($lnk); $sc.TargetPath = $exe; $sc.WorkingDirectory = $dest; $sc.Description = 'Hold a key, talk, let go.'; $sc.Save()
$desk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Murmur.lnk'
$sc = $sh.CreateShortcut($desk); $sc.TargetPath = $exe; $sc.WorkingDirectory = $dest; $sc.Description = 'Hold a key, talk, let go.'; $sc.Save()

# Open at login (turn off in Settings > General)
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Murmur -Value "`"$exe`" --background"

Start-Process $exe
Write-Host "Installed to $exe"
