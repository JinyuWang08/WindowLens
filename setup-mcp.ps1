[CmdletBinding()]
param(
    [string]$PythonPath,
    [string]$WheelDir
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'WindowLens.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build WindowLens.exe first with .\build.ps1' }
$envDir = Join-Path $PSScriptRoot '.venv'
$cfg = Join-Path $PSScriptRoot 'codex.local.toml'
$entry = Join-Path $PSScriptRoot 'server.py'
$local = Join-Path $envDir 'Scripts\python.exe'
if (Test-Path -LiteralPath $cfg) { throw 'codex.local.toml already exists. Use a fresh directory.' }
if (Test-Path -LiteralPath $envDir) { throw 'Refusing to overwrite .venv. Use a fresh directory.' }
$selector = @()
if (-not $PythonPath) {
    if (Get-Command py.exe -ErrorAction SilentlyContinue) {
        $PythonPath = 'py.exe'
        $selector = @('-3.12')
    } else { $PythonPath = 'python.exe' }
}
& $PythonPath @selector -I -c "import sys,struct; sys.exit(0 if sys.version_info[:2]==(3,12) and struct.calcsize('P')==8 else 1)"
if ($LASTEXITCODE -ne 0) { throw 'Use -PythonPath to select a 64-bit Python 3.12 executable.' }
$offline = @()
if (-not $WheelDir -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'wheels'))) {
    $WheelDir = Join-Path $PSScriptRoot 'wheels'
}
if ($WheelDir) {
    $offline = @('--no-index','--find-links',(Resolve-Path -LiteralPath $WheelDir).Path)
}
& $PythonPath @selector -I -m venv $envDir
if ($LASTEXITCODE -ne 0) { throw 'Could not create .venv.' }
& $local -I -m pip --isolated install --disable-pip-version-check --no-input --only-binary=:all: @offline -r (Join-Path $PSScriptRoot 'requirements.lock')
if ($LASTEXITCODE -ne 0) { throw 'Dependency installation failed. Check your connection or offline wheel directory.' }
& $local -I -m pip --isolated check --disable-pip-version-check
if ($LASTEXITCODE -ne 0) { throw 'Dependency check failed.' }
& $local -I -c "import json,pathlib,sys; a,b,c=sys.argv[1:]; p=pathlib.Path(c); q=lambda x:json.dumps(x,ensure_ascii=False); p.write_text('[mcp_servers.windowlens]\ncommand = '+q(a)+'\nargs = ['+q('-I')+', '+q(b)+']\nstartup_timeout_sec = 25\ntool_timeout_sec = 150\nenabled = true\n',encoding='utf8')" $local $entry $cfg
if ($LASTEXITCODE -ne 0) { throw 'Could not create the MCP configuration example.' }
Write-Host "Ready. Merge the server block from $cfg into the client configuration."
Write-Host "No changes were made to your Codex settings."
