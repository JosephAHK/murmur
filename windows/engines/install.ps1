# Installs one engine: its own Python venv (pinned requirements) and its model weights.
#   powershell -ExecutionPolicy Bypass -File engines\install.ps1 <engine>     e.g. parakeet
# Prints "STEP <text>" lines the app shows as progress. Safe to re-run.
#
# With an NVIDIA GPU (nvidia-smi present), PyTorch comes from the CUDA index and gpu.txt is added;
# otherwise the CPU builds are installed (cpu.txt). Set MURMUR_FORCE_CPU=1 to force CPU.
param([Parameter(Mandatory = $true)][string]$Engine)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Engines = $PSScriptRoot
$Root = if ($env:MURMUR_HOME) { $env:MURMUR_HOME } else { Split-Path $Engines -Parent }
$Dir = Join-Path $Engines $Engine
if (-not (Test-Path (Join-Path $Dir 'server.py'))) { Write-Output "unknown engine: $Engine"; exit 2 }

function Step($t) { Write-Output "STEP $t" }
function Run($exe, [string[]]$a) {
    & $exe @a
    if ($LASTEXITCODE -ne 0) { throw "$exe $($a -join ' ') failed with exit code $LASTEXITCODE" }
}

# uv: on PATH, or our own copy in <root>\bin
$uv = (Get-Command uv -ErrorAction SilentlyContinue).Source
if (-not $uv -and (Test-Path "$Root\bin\uv.exe")) { $uv = "$Root\bin\uv.exe" }
if (-not $uv) {
    Step 'Installing uv (Python package manager)'
    New-Item -ItemType Directory -Force "$Root\bin" | Out-Null
    $env:UV_UNMANAGED_INSTALL = "$Root\bin"
    $env:INSTALLER_NO_MODIFY_PATH = '1'
    Invoke-RestMethod https://astral.sh/uv/install.ps1 | Invoke-Expression | Out-Null
    $uv = "$Root\bin\uv.exe"
}

$gpu = -not $env:MURMUR_FORCE_CPU -and [bool](Get-Command nvidia-smi -ErrorAction SilentlyContinue)
# uv keeps its Python builds and download cache under <root> too, so nothing lands elsewhere.
$env:UV_PYTHON_INSTALL_DIR = "$Root\python"
$env:UV_CACHE_DIR = "$Root\cache\uv"
$env:UV_LINK_MODE = 'copy'

Push-Location $Dir
try {
    $py = Join-Path $Dir '.venv\Scripts\python.exe'
    Step 'Creating Python environment'
    if (-not (Test-Path $py)) { Run $uv @('venv', '-q', '--python', '3.12', '.venv') }

    if (Test-Path 'torch.txt') {
        $torch = (Get-Content 'torch.txt' -Raw).Trim()
        $index = if ($gpu) { 'https://download.pytorch.org/whl/cu130' } else { 'https://download.pytorch.org/whl/cpu' }
        Step ("Installing PyTorch (" + $(if ($gpu) { 'CUDA' } else { 'CPU' }) + ')')
        Run $uv @('pip', 'install', '-q', '--python', $py, '--index-url', $index, $torch)
    }
    Step 'Installing packages'
    Run $uv @('pip', 'install', '-q', '--python', $py, '-r', 'requirements.txt')
    $extra = if ($gpu) { 'gpu.txt' } else { 'cpu.txt' }
    if (Test-Path $extra) { Run $uv @('pip', 'install', '-q', '--python', $py, '-r', $extra) }

    $env:HF_HOME = "$Root\models\hf"
    $env:HF_HUB_DISABLE_TELEMETRY = '1'
    $env:HF_HUB_DISABLE_SYMLINKS_WARNING = '1'
    $env:HF_HUB_DISABLE_PROGRESS_BARS = '1'
    $env:PYTHONUNBUFFERED = '1'
    foreach ($line in Get-Content 'models.txt') {
        $parts = @($line.Trim() -split '\s+' | Where-Object { $_ })
        if ($parts.Count -eq 0) { continue }
        Run $py (@('-I', (Join-Path $Engines 'download.py')) + $parts)
    }
    New-Item -ItemType File -Force '.installed' | Out-Null
    Step 'Done'
} finally {
    Pop-Location
}
