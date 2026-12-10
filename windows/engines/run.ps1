# Starts one engine by hand (the app does the same thing itself). The model stays loaded; logs go to stdout.
#   powershell -ExecutionPolicy Bypass -File engines\run.ps1 <engine> [port]
param([Parameter(Mandatory = $true)][string]$Engine, [int]$Port = 0)
$Engines = $PSScriptRoot
$Root = if ($env:MURMUR_HOME) { $env:MURMUR_HOME } else { Split-Path $Engines -Parent }
$Dir = Join-Path $Engines $Engine
$py = Join-Path $Dir '.venv\Scripts\python.exe'
if (-not (Test-Path $py)) { Write-Output "not installed: run engines\install.ps1 $Engine"; exit 3 }
$env:HF_HOME = "$Root\models\hf"
$env:HF_HUB_OFFLINE = '1'
$env:PYTHONUNBUFFERED = '1'
$env:MURMUR_CACHE = "$Root\cache"
if ($Port) { $env:PORT = "$Port" }
& $py -I (Join-Path $Dir 'server.py')
