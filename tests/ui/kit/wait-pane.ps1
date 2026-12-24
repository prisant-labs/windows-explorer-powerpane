# Waits until PowerPane's pane shows an element with this name, for at most $TimeoutSec. helpers.ps1 and
# world.ps1 both load this file, so the demo world's reset and the jobs wait in the same way.
# A fixed wait of 8 to 10 s is not enough on a busy PC: in the full run of 2026-12-24 the pane took 11.6 to
# 25.3 s, and four jobs looked for it too early, although the app started and attached each time.
# The default is the pane's own gear, which every pane has. Pass the name of a pin or a tab when the next
# step needs it. This only waits: a pane that never comes still fails the check that needs it. The runners
# repeat the note beside the verdict, so a slow start that passes is still seen (Get-RunNotes looks for
# "waited N s more for the pane"). The note goes to the host, so a caller's output stays its own.
function Wait-PaneShown([string]$Shows = 'Settings', [int]$TimeoutSec = 40) {
    Add-Type -AssemblyName WindowsBase, UIAutomationClient, UIAutomationTypes
    $app = 'PowerPane'
    if (Test-Path 'C:\PowerPaneKit\app-name.txt') { $app = (Get-Content 'C:\PowerPaneKit\app-name.txt' -TotalCount 1).Trim() }
    $AE = [System.Windows.Automation.AutomationElement]
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $ready = $false
    do {
        foreach ($proc in @(Get-Process $app -ErrorAction SilentlyContinue)) {
            $cond = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition ($AE::NameProperty), $Shows, ([System.Windows.Automation.PropertyConditionFlags]::IgnoreCase)),
                (New-Object System.Windows.Automation.PropertyCondition ($AE::ProcessIdProperty), $proc.Id))
            try {
                $el = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
                if ($el -and -not $el.Current.BoundingRectangle.IsEmpty) { $ready = $true; break }
            } catch { }   # The element went away while it was read. Look again.
        }
        if (-not $ready) { Start-Sleep -Milliseconds 300 }
    } while (-not $ready -and $clock.Elapsed.TotalSeconds -lt $TimeoutSec)
    if ($ready -and $clock.Elapsed.TotalSeconds -le 2) { return }
    Write-Host ("NOTE  waited {0:N1} s more for the pane: {1}" -f $clock.Elapsed.TotalSeconds, $(if ($ready) { "it shows '$Shows'" } else { "'$Shows' never came" }))
    Start-Sleep -Milliseconds 1500   # A pane that has just appeared is still being laid out.
}
