param([string]$Python = "python")

$ErrorActionPreference = "Stop"
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
. (Join-Path $projectRoot "tools/Use-ProjectCache.ps1")
$environmentDirectory = Join-Path $projectRoot ".local/capture-venv"
$capturePython = Join-Path $environmentDirectory "Scripts/python.exe"
if (-not (Test-Path -LiteralPath $capturePython)) {
    & $Python -m venv $environmentDirectory
    if ($LASTEXITCODE -ne 0) { throw "Could not create the capture environment." }
}
& $capturePython -m pip install -r (Join-Path $PSScriptRoot "requirements.txt")
if ($LASTEXITCODE -ne 0) { throw "Could not install capture dependencies." }
$caDirectory = Join-Path $projectRoot "research/private/capture/ca"
& $capturePython -c 'import sys; from mitmproxy.certs import CertStore; CertStore.from_store(sys.argv[1], "mitmproxy", 2048); print("Capture CA ready")' $caDirectory
if ($LASTEXITCODE -ne 0) { throw "Could not initialize the private capture CA." }
Write-Host "Capture environment ready: $capturePython"
