# Temporary test window without keyboard focus, clicks or keystrokes.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    & powershell.exe -NoProfile -File $PSCommandPath
    if ($LASTEXITCODE -ne 0) { throw 'Test failed' }
    return
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -WarningAction SilentlyContinue -ReferencedAssemblies System.Windows.Forms -TypeDefinition @"
public sealed class TestWindow : System.Windows.Forms.Form {
    protected override bool ShowWithoutActivation { get { return true; } }
}
"@
function Assert-Result($condition, $reason) {
    if (!$condition) { throw $reason }
}
function Invoke-LensTest([string]$options, [switch]$update) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path (Split-Path -Parent $PSScriptRoot) 'WindowLens.exe'
    $psi.Arguments = "$options --hwnd $($form.Handle.ToInt64()) --pid $PID"
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $p = [Diagnostics.Process]::Start($psi)
    try {
        $stream = $p.StandardOutput.ReadToEndAsync()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!$p.HasExited) {
            if ($timer.Elapsed.TotalSeconds -gt 35) { throw 'Test worker timed out' }
            [Windows.Forms.Application]::DoEvents()
            if ($update -and $timer.ElapsedMilliseconds -gt 1200) {
                $button.Enabled = $false
                $check.Checked = $true
                $extra.Visible = $false
                $newLabel.Visible = $true
                $update = $false
            }
            Start-Sleep -Milliseconds 4
        }
        $raw = $stream.GetAwaiter().GetResult()
        Assert-Result ($p.ExitCode -eq 0) $raw
        Assert-Result ($raw -notmatch 'FAKE_SECRET|PROTECTED_LABEL') 'Protected data in response'
        return ($raw | ConvertFrom-Json)
    } finally {
        if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() }
        $p.Dispose()
    }
}
$form = New-Object TestWindow
try {
    $form.Text = 'WindowLens test'
    $form.ShowInTaskbar = $false
    $form.Opacity = 0.01
    $form.Width = 210
    $form.Height = 220
    $form.FormBorderStyle = 'None'
    $form.Show()
    [Windows.Forms.Application]::DoEvents()
    $empty = Invoke-LensTest 'read --summary'
    Assert-Result ($empty.stats.coverage -eq 'containers_only' -and $empty.stats.retries -eq 1) 'Empty shell warning'
    $button = New-Object Windows.Forms.Button
    $button.Text = '保存草稿'
    $button.Width = 120
    $password = New-Object Windows.Forms.TextBox
    $password.Top = 36
    $password.UseSystemPasswordChar = $true
    $password.AccessibleName = 'PROTECTED_LABEL'
    $password.Text = 'FAKE_SECRET'
    $extra = New-Object Windows.Forms.Button
    $extra.Top = 72
    $extra.AccessibleName = ('A' * 172) + '末尾匹配'
    $check = New-Object Windows.Forms.CheckBox
    $check.Text = '选项'
    $check.Top = 104
    $newLabel = New-Object Windows.Forms.Label
    $newLabel.Text = '已保存'
    $newLabel.Top = 140
    $newLabel.Visible = $false
    $form.Controls.AddRange(@($button,$password,$extra,$check,$newLabel))
    [Windows.Forms.Application]::DoEvents()
    $tree = Invoke-LensTest 'read --boxes'
    Assert-Result (@($tree.nodes | Where-Object protected).Count -ge 1) 'Expected protected node'
    $match = Invoke-LensTest 'read --role Button --find 保存'
    Assert-Result ($match.stats.matched -eq 1 -and $match.nodes[0].name -eq '保存草稿') 'Chinese filter'
    $late = Invoke-LensTest 'read --find 末尾匹配'
    Assert-Result ($late.stats.matched -eq 1 -and $late.nodes[0].name -match '末尾匹配') 'Match after 140 chars'
    Assert-Result (($tree.nodes | Where-Object name -eq '保存草稿').xywh.Count -eq 4) 'Bounds'
    $summary = Invoke-LensTest 'read --summary'
    Assert-Result (!$summary.nodes -and $summary.stats.roles.Button -ge 1) 'Summary'
    $small = Invoke-LensTest 'read --limit 1'
    Assert-Result ($small.stats.partial -and $small.stats.limitHit) 'Limit reporting'
    $watch = Invoke-LensTest "watch --timeout 4500" -update
    Assert-Result ($watch.status -eq 'changed' -and $watch.events -gt 0) 'Scoped change event'
    $button.Enabled = $true; $check.Checked = $false; $extra.Visible = $true; $newLabel.Visible = $false
    $wait = Invoke-LensTest "wait --find 已保存 --timeout 4500" -update
    Assert-Result ($wait.status -eq 'found' -and $wait.match.name -eq '已保存') 'Wait for new text'
    $button.Enabled = $true; $check.Checked = $false; $extra.Visible = $true; $newLabel.Visible = $false
    $fallback = Invoke-LensTest "wait --find 已保存 --fallback 1 --timeout 4500" -update
    Assert-Result ($fallback.status -eq 'found' -and $fallback.subscriptions -eq 0 -and $fallback.timerWakes -ge 1) 'Fallback'
    $button.Enabled = $true; $check.Checked = $false; $extra.Visible = $true; $newLabel.Visible = $false
    $quiet = Invoke-LensTest "wait --find 不存在的控件 --timeout 3100"
    Assert-Result ($quiet.status -eq 'timeout' -and $quiet.checks -le 3) 'Quiet timeout'
    "PASS: event count $($watch.events), timed fallback, quiet wait $($quiet.checks) checks, $($quiet.cpuMs) CPU ms in $($quiet.elapsedMs) ms"
    $delta = Invoke-LensTest 'diff --ms 1800' -update
    $save = $delta.changed | Where-Object { $_.current.name -eq '保存草稿' }
    Assert-Result ($save.current.disabled -and !$save.previous.disabled) 'Button state diff'
    Assert-Result (@($delta.added | Where-Object name -eq '已保存').Count -eq 1) 'Added label'
    Assert-Result (@($delta.removed | Where-Object role -eq 'Button').Count -eq 1) 'Removed button'
    $toggle = $delta.changed | Where-Object { $_.current.role -eq 'CheckBox' }
    Assert-Result ($toggle.previous.toggle -eq 'Off' -and $toggle.current.toggle -eq 'On') 'Toggle state'
    'PASS: empty shell, privacy, search, long label, bounds, summary, limit, add/remove, disabled and toggle'
} finally { $form.Dispose() }
