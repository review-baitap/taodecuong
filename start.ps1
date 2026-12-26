param(
    [int]$Port = 8080,
    [switch]$NoBrowser
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root "bin\server.exe"

if (-not (Test-Path $exe)) {
    & (Join-Path $root "build.ps1")
}

Write-Host "Starting ExamPlatform server at http://localhost:$Port/"
if (-not $NoBrowser) {
    Start-Process "http://localhost:$Port/"
}
& $exe --port $Port --root $root
