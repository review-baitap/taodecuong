$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$outExe = Join-Path $root "bin\server.exe"
$serverDir = Join-Path $root "server"

if (-not (Test-Path (Join-Path $root "bin"))) {
    New-Item -ItemType Directory -Force -Path (Join-Path $root "bin") | Out-Null
}

$files = Get-ChildItem -Path $serverDir -Filter "*.cs" | ForEach-Object { $_.FullName }

& $csc /nologo /utf8output /codepage:65001 /optimize+ /target:exe /out:$outExe `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Xml.dll `
    /r:System.Xml.Linq.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Web.Extensions.dll `
    $files

if ($LASTEXITCODE -ne 0) {
    throw "Compile failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $outExe"
