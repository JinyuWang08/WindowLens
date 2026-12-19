# Disposable WPF document. Emit its handle, then exit when the test closes stdin.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -TypeDefinition @"
using System;
using System.Threading.Tasks;
public static class FixtureLifetime {
    public static readonly Task<string> Closed = Task.Run(() => Console.ReadLine());
}
"@
$window = New-Object Windows.Window
$window.ShowActivated = $false
$window.ShowInTaskbar = $false
$window.Opacity = 0.01
$window.Width = 260
$window.Height = 150
$editor = New-Object Windows.Controls.RichTextBox
$editor.IsReadOnly = $true
foreach ($line in @('LocalQuestion', 'Sample response', 'DONE')) {
    $p = New-Object Windows.Documents.Paragraph
    $p.Inlines.Add($line)
    $editor.Document.Blocks.Add($p)
}
$window.Content = $editor
try {
    $window.Show()
    $hwnd = ([Windows.Interop.WindowInteropHelper]::new($window)).Handle.ToInt64()
    [Console]::WriteLine($hwnd)
    [Console]::Out.Flush()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (![FixtureLifetime]::Closed.IsCompleted -and $clock.Elapsed.TotalSeconds -lt 90) {
        $window.Dispatcher.Invoke([action]{}, [Windows.Threading.DispatcherPriority]::Background)
        Start-Sleep -Milliseconds 5
    }
} finally { $window.Close() }
