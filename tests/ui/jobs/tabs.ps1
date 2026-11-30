# Suite job: Windows 11 tabs must never cover the pane (prisant-labs/windows-explorer-powerpane#4, lso2/QuickPane#3).
# Built from the earlier untracked job tabs-verify.ps1. Every step must end with allTabsClearPane=True. After a tab change,
# a tab may cover the pane only briefly, right after the key: opening or closing a tab makes Explorer
# lay out every tab at full width over the pane for about 15 to 30 ms before PowerPane moves them back
# (a sample-by-sample probe, 2026-11-29), and a new tab took up to 302 ms to clear in the same runs.
# A tab that covers the pane later than $LateMs after the key is a visible flicker, and fails.
. C:\PowerPaneKit\suite-lib.ps1
$LateMs = 600

function Step([string]$What) {
    $line = Get-TabLayout | Select-Object -First 1
    Check "tabs clear the pane: $What" ($line -match 'allTabsClearPane=True') $line
}
function Settle([string]$Keys, [int]$Ms = 1500) {
    $h = Get-ExplorerWindow
    [void][QpIn]::SetForegroundWindow($h); Start-Sleep -Milliseconds 300
    $sw = [Diagnostics.Stopwatch]::StartNew()
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    $lastCovered = -1; $coveredSamples = 0; $samples = 0; $ok = $false
    while ($sw.ElapsedMilliseconds -lt $Ms) {
        $ok = (Get-TabLayout | Select-Object -First 1) -match 'allTabsClearPane=True'
        $samples++
        if (-not $ok) { $lastCovered = $sw.ElapsedMilliseconds; $coveredSamples++ }
        Start-Sleep -Milliseconds 20
    }
    Check "tab change $Keys never covers the pane after $LateMs ms" ($ok -and $lastCovered -le $LateMs) ("lastCoveredMs=$lastCovered coveredSamples=$coveredSamples of $samples, ends clear=$ok")
}

Close-Menu
Set-ExplorerMaximized; Start-Sleep -Seconds 2
Step 'one tab, maximized'
Settle '^t'; Step 'second tab'
Settle '^t'; Step 'third tab'
$h = Get-ExplorerWindow
[void][QpIn]::ShowWindow($h, 9); Start-Sleep -Seconds 3
Step 'after restore'
Settle '^{TAB}'; Step 'after Ctrl+Tab'
Settle '^1'; Step 'after Ctrl+1'
Settle '^w'; Step 'after closing the first tab'
[void][QpIn]::ShowWindow($h, 3); Start-Sleep -Seconds 3
Step 'after maximize, first tab gone'
Save-ExplorerWindow 'suite-tabs-final' | Out-Null
Write-Result
