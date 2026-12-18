<#
.SYNOPSIS
  Prepare an isolated tests/.testenv Python environment and run tests/mcp_client.py
  against bin/SoraMusic.Mcp.exe over stdio (official Python MCP SDK).

.DESCRIPTION
  - Creates tests/.testenv from the ACE-Music base interpreter using uv.
  - Keeps uv cache and temp files inside the project (tests/.cache/).
  - Installs tests/requirements.txt through the Huawei Cloud PyPI mirror.
  - Runs with relative paths only; the MCP exe defaults to <project>/bin/SoraMusic.Mcp.exe
    and can be overridden with -Exe (absolute, or relative to the current directory).
  - Default run is read-only.  -Generate additionally submits a real 6-second
    instrumental task, polls sora_get until complete and exports a wav.
  - Never calls sora_stop / sora_start / sora_cancel.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tests\sdk.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tests\sdk.ps1 -Generate -TimeoutSeconds 900
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tests\sdk.ps1 -Exe C:\path\to\SoraMusic.Mcp.exe
#>
[CmdletBinding()]
param(
    # Forward a real 6s instrumental generate + poll + wav export test.
    [switch]$Generate,
    # Optional override for bin\SoraMusic.Mcp.exe (absolute or cwd-relative).
    [string]$Exe,
    # Generation poll timeout forwarded to mcp_client.py --timeout.
    [double]$TimeoutSeconds = 600,
    # Seconds between sora_get polls.
    [double]$PollInterval = 3,
    # Per tool-call read timeout.
    [double]$CallTimeout = 120,
    # Recreate tests/.testenv from scratch.
    [switch]$Recreate,
    # Force reinstall requirements into the existing environment.
    [switch]$Reinstall,
    # External tools; defaults follow the local ACE-Music installation.
    [string]$Uv = $env:SORA_TEST_UV,
    [string]$BasePython = $env:SORA_TEST_PYTHON,
    [string]$Mirror = $env:SORA_TEST_PYPI,
    # Extra raw arguments appended to mcp_client.py.
    [string[]]$TestArgs = @()
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if (-not $Uv -and $env:SORA_ACE_ROOT) { $Uv = Join-Path $env:SORA_ACE_ROOT 'uv.exe' }
if (-not $BasePython -and $env:SORA_ACE_ROOT) { $BasePython = Join-Path $env:SORA_ACE_ROOT 'python/python.exe' }
if (!$Uv -or !$BasePython) { throw 'Set SORA_ACE_ROOT or pass -Uv and -BasePython.' }
if (-not $Mirror) { $Mirror = 'https://mirrors.huaweicloud.com/repository/pypi/simple' }

$projectRoot = Split-Path -Parent $PSScriptRoot
$testsDir = Join-Path $projectRoot 'tests'
$envDir = Join-Path $testsDir '.testenv'
$envPython = Join-Path $envDir 'Scripts\python.exe'
$cacheDir = Join-Path $testsDir '.cache'
$uvCache = Join-Path $cacheDir 'uv'
$tmpDir = Join-Path $cacheDir 'tmp'
$requirements = Join-Path $testsDir 'requirements.txt'
$client = Join-Path $testsDir 'mcp_client.py'

function Fail([string]$message) {
    Write-Host "ERROR: $message" -ForegroundColor Red
    exit 1
}

# Keep everything the toolchain writes inside the project.
New-Item -ItemType Directory -Force -Path $cacheDir, $uvCache, $tmpDir | Out-Null
$env:UV_CACHE_DIR = $uvCache
$env:TMP = $tmpDir
$env:TEMP = $tmpDir
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'

Push-Location $projectRoot
try {
    # Make sure tests/.cache and tests/.testenv are ignored by this local repo without
    # touching tracked files: use .git/info/exclude when .gitignore does not cover them.
    function Test-IgnoreLine([string]$path, [string]$pattern) {
        if (-not (Test-Path -LiteralPath $path)) { return $false }
        return [bool](Select-String -Path $path -SimpleMatch -Pattern $pattern -Quiet)
    }
    $gitIgnore = Join-Path $projectRoot '.gitignore'
    $exclude = Join-Path $projectRoot '.git\info\exclude'
    $needed = @()
    foreach ($pattern in @('.cache/', '.testenv/')) {
        if (-not (Test-IgnoreLine $gitIgnore $pattern) -and -not (Test-IgnoreLine $exclude $pattern)) {
            $needed += $pattern
        }
    }
    if ($needed.Count -gt 0 -and (Test-Path -LiteralPath (Join-Path $projectRoot '.git'))) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $exclude) | Out-Null
        foreach ($pattern in $needed) {
            Add-Content -Path $exclude -Encoding ASCII -Value ("tests/" + $pattern)
            Write-Host "Ignored tests/$pattern via .git/info/exclude"
        }
    }

    if (-not (Test-Path -LiteralPath $Uv)) { Fail "uv.exe not found: $Uv (override with -Uv)" }
    if (-not (Test-Path -LiteralPath $BasePython)) { Fail "base python not found: $BasePython (override with -BasePython)" }

    if ($Recreate -and (Test-Path -LiteralPath $envDir)) {
        Write-Host "Recreating $envDir ..."
        Remove-Item -Recurse -Force -LiteralPath $envDir
    }

    if (-not (Test-Path -LiteralPath $envPython)) {
        Write-Host "Creating isolated venv tests\.testenv (uv + $BasePython) ..."
        & $Uv venv $envDir --python $BasePython --no-project --clear 2>&1 | ForEach-Object { Write-Host "  $_" }
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $envPython)) {
            Fail "uv venv failed (exit $LASTEXITCODE)"
        }
    }

    $needInstall = $Reinstall.IsPresent
    if (-not $needInstall) {
        & $envPython -c "import mcp" 2>$null
        if ($LASTEXITCODE -ne 0) { $needInstall = $true }
    }
    if ($needInstall) {
        Write-Host "Installing tests\requirements.txt via $Mirror ..."
        & $Uv pip install --python $envPython -r $requirements --index-url $Mirror --cache-dir $uvCache 2>&1 |
            ForEach-Object { Write-Host "  $_" }
        if ($LASTEXITCODE -ne 0) { Fail "uv pip install failed (exit $LASTEXITCODE)" }
    }

    # Verify the official SDK imports before touching the server.
    & $envPython -c "import sys, mcp, importlib.metadata as m; print('python', sys.version.split()[0], '| mcp', m.version('mcp'))"
    if ($LASTEXITCODE -ne 0) { Fail "mcp SDK import check failed" }

    $clientArgs = @($client, '--timeout', "$TimeoutSeconds", '--poll-interval', "$PollInterval", '--call-timeout', "$CallTimeout")
    if ($Generate) { $clientArgs += '--generate' }
    if ($Exe) { $clientArgs += @('--exe', $Exe) }
    if ($TestArgs) { $clientArgs += $TestArgs }

    Write-Host "Running: $envPython $($clientArgs -join ' ')"
    & $envPython @clientArgs
    $exit = $LASTEXITCODE
    Write-Host "Test exit code: $exit"
    exit $exit
}
finally {
    Pop-Location
}
