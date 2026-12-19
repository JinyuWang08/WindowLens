[CmdletBinding()]
param([string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$base = 'WindowLens-2.1.0'
$installer = Join-Path $OutDir "$base-Setup-x64.exe"
$portable = Join-Path $OutDir "$base-win-x64.zip"
$sums = Join-Path $OutDir 'SHA256SUMS.txt'
foreach ($file in @($installer,$portable,$sums)) {
    if (Test-Path -LiteralPath $file) { throw "Output already exists. Use a fresh -OutDir. $file" }
}
& (Join-Path $root 'build.ps1')
$version = (& (Join-Path $root 'WindowLens.exe') --version | ConvertFrom-Json).version
if ($version -ne '2.1.0') { throw 'Unexpected executable version.' }
if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }
$paths = foreach ($n in 'WindowLens.exe','server.py','setup-mcp.ps1','requirements.lock','START-HERE.md') {
    (Get-Item -LiteralPath (Join-Path $root $n)).FullName
}
$resources = foreach ($file in $paths) {
    if ($file.Contains(',')) { throw 'The compiler requires a build path without commas.' }
    "/resource:$file,payload.$([IO.Path]::GetFileName($file))"
}
& $compiler /nologo /optimize+ /platform:x64 /target:winexe /codepage:65001 /reference:System.Windows.Forms.dll "/out:$installer" @resources (Join-Path $PSScriptRoot 'Setup.cs')
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
Compress-Archive -LiteralPath $paths -DestinationPath $portable
@($installer,$portable) | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($_))"
} | Set-Content -Encoding Ascii -LiteralPath $sums
Write-Host "Built $OutDir"
