$ErrorActionPreference = "Stop"
$fx = Join-Path $env:windir "Microsoft.NET\Framework64\v4.0.30319"
$refs = "WPF\UIAutomationClient.dll","WPF\UIAutomationTypes.dll","WPF\WindowsBase.dll","System.Web.Extensions.dll"
$references = foreach ($file in $refs) { "/reference:$(Join-Path $fx $file)" }
& "$fx\csc.exe" /nologo /optimize+ /platform:x64 /codepage:65001 @references "/out:$PSScriptRoot\WindowLens.exe" "$PSScriptRoot\WindowLens.cs" "$PSScriptRoot\Events.cs"
if ($LASTEXITCODE -ne 0) { throw "Compilation failed" }
