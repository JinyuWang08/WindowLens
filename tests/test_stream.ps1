# Prove true append, replacement and marker gating with a private mutable UIA document.
$ErrorActionPreference="Stop"
Add-Type -AssemblyName PresentationFramework
$window=New-Object Windows.Window
$window.ShowActivated=$false
$window.ShowInTaskbar=$false
$window.Width=240
$window.Height=145
$window.WindowStyle='None'
$window.Opacity=0.01
$editor=New-Object Windows.Controls.RichTextBox
$editor.IsReadOnly=$true
$window.Content=$editor
function Set-TestText([string]$body) {
    $editor.Document.Blocks.Clear()
    foreach($line in $body.Split([char]10)){
        $paragraph=New-Object Windows.Documents.Paragraph
        $paragraph.Inlines.Add($line)
        $editor.Document.Blocks.Add($paragraph)
    }
}
function Invoke-DocumentTest([string]$options,[switch]$stream,[switch]$rewrite) {
    $start=New-Object Diagnostics.ProcessStartInfo
    $start.FileName=Join-Path (Split-Path -Parent $PSScriptRoot) 'WindowLens.exe'
    $start.Arguments="$options --hwnd $hwnd --pid $PID --anchor LensQuestion --marker DONE"
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true
    $start.StandardOutputEncoding=[Text.Encoding]::UTF8
    $worker=[Diagnostics.Process]::Start($start)
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $phase=0
    try {
        $task=$worker.StandardOutput.ReadToEndAsync()
        while(!$worker.HasExited) {
            if ($clock.Elapsed.TotalSeconds -gt 35) { throw 'Test worker timed out' }
            $window.Dispatcher.Invoke([action]{},[Windows.Threading.DispatcherPriority]::Background)
            if($stream -and $phase -eq 0 -and $clock.ElapsedMilliseconds -gt 1750){
                $draft=if($rewrite){'Draft to replace'}else{'Part A, Part B'}
                Set-TestText "LensQuestion`n$draft"
                $phase=1
            }
            if($stream -and $phase -eq 1 -and $clock.ElapsedMilliseconds -gt 3600){
                Set-TestText "LensQuestion`nPart A, Part B, Part C`nDONE"
                $phase=2
            }
            Start-Sleep -Milliseconds 5
        }
        $raw=$task.Result
        if($worker.ExitCode -ne 0){throw $raw}
        $raw | ConvertFrom-Json
    } finally {
        if (!$worker.HasExited) { $worker.Kill(); $worker.WaitForExit() }
        $worker.Dispose()
    }
}
try {
    Set-TestText "LensQuestion`nPart A"
    $window.Show()
    $hwnd=([Windows.Interop.WindowInteropHelper]::new($window)).Handle.ToInt64()
    $first=Invoke-DocumentTest "document"
    if($first.text -cne "Part A"){throw "first read $($first.status)"}
    $done=Invoke-DocumentTest "complete --timeout 9000 --stable 650" -stream
    if($done.status -ne "completed" -or $done.elapsedMs -lt 2700){throw "premature or missed completion $($done.status)"}
    Set-TestText "LensQuestion`nPart A"
    $combined=Invoke-DocumentTest "collect --timeout 9000 --stable 650" -stream
    if(!$combined.verified -or $combined.result.text -cne 'Part A, Part B, Part C' -or $combined.updates -lt 2){throw 'combined stream failed'}
    $next=Invoke-DocumentTest "incremental --cursor $($first.cursor)"
    if($next.text -cne ", Part B, Part C" -or !$next.markerFound){throw "wrong suffix $($next.status)"}
    Set-TestText "LensQuestion`nReplaced"
    $reset=Invoke-DocumentTest "incremental --cursor $($next.cursor)"
    if($reset.status -ne "reset_required"){throw "changed prefix not detected"}
    $rewritten=Invoke-DocumentTest "collect --timeout 9000 --stable 650" -stream -rewrite
    if(!$rewritten.verified -or $rewritten.rewrites -lt 1 -or $rewritten.result.text -cne 'Part A, Part B, Part C'){throw ('rewrite mismatch '+($rewritten | ConvertTo-Json -Compress))}
    "Rewrites: $($rewritten.rewrites) verified: $($rewritten.verified)"
    "PASS: streamed text, pause, completion, append and rewrite, $($done.events) events, $($done.checks) checks"
} finally { $window.Close() }
