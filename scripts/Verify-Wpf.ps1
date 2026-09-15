param(
    [string]$ApplicationPath = "$PSScriptRoot/../Rovo/bin/Release/net10.0-windows/Rovo.exe"
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The WPF smoke check requires Windows and PowerShell 7.' }
$resolvedApplication = (Resolve-Path -LiteralPath $ApplicationPath).Path
$app = Start-Process -FilePath $resolvedApplication -WindowStyle Hidden -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $app.Refresh()
        if ($app.HasExited) { throw "Rovo exited before showing its window (exit $($app.ExitCode))." }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($app.MainWindowHandle -eq [IntPtr]::Zero -or $app.MainWindowTitle -ne 'Rovo') {
        throw 'Rovo did not create its main window.'
    }
    if (-not $app.Responding) { throw 'The Rovo window is not responding.' }
    if (-not $app.CloseMainWindow()) { throw 'Could not request a normal window close.' }
    if (-not $app.WaitForExit(10000)) { throw 'Rovo did not close within 10 seconds.' }
    if ($app.ExitCode -ne 0) { throw "Rovo exited with code $($app.ExitCode)." }
    Write-Output 'Rovo created a responsive main window and closed normally.'
} finally {
    $app.Refresh()
    if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    $app.Dispose()
}
