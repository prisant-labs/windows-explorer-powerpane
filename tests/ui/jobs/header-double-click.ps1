# Suite job: what a double-click on a tab or a group's name does (#368). The default is Expand or
# collapse, a setting can choose Rename or Do nothing, a double-click on a multi-tab group's arrow toggles
# it once, the group and tab menus can expand or collapse, a renamed group keeps its open state, and a
# double press on a header's "+" button never renames. Since 2026-12-23 every start waits up to 40 s for
# the pane (Start-PaneReady), because a slow start failed the job.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name headerdc -File tests\ui\jobs\header-double-click.ps1 -TimeoutSec 600
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1
Add-Type -AssemblyName System.Windows.Forms

$settingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'
$tabs = 'Apollo', 'Borealis', 'Docs'
$pins = 'Atlas', 'Beacon', 'Dossier'
$projects = "$script:GroupsDir\01_Projects"
$t0 = [datetime]'2026-11-01 09:00'

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    for ($i = 0; $i -lt 3; $i++) {
        [void](New-PinAt ("$projects\0{0}_{1}" -f ($i + 1), $tabs[$i]) 1 $pins[$i] $t0)
    }
    [void](New-PinAt "$script:GroupsDir\02_Clients\01_Clients" 1 'Contract' $t0)
}

# Sets the stored choice while the app is stopped. Null removes the key, which means the default.
function Set-Choice([string]$Id) {
    if (-not (Test-Path $settingsPath)) { return }
    $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
    if ($s.PSObject.Properties['headerDoubleClick']) { $s.PSObject.Properties.Remove('headerDoubleClick') }
    if ($Id) { $s | Add-Member -NotePropertyName 'headerDoubleClick' -NotePropertyValue $Id }
    [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}
# Starts the app and waits until the pane shows its tabs, for at most 40 s. Start-Pane alone waits a
# fixed 10 to 12 s. On a busy PC the pane took 14.5 s, so the next step did not find its tab (2026-12-23). If
# the tabs never come, the next check fails as it did before. The runners repeat the note beside the
# verdict, so a slow start that passes is still seen.
function Start-PaneReady {
    Start-Pane
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $ready = [bool](Find-InPane 'Borealis' 40)
    if (-not $ready -or $clock.Elapsed.TotalSeconds -gt 2) {
        Note ("waited {0:N1} s more for the pane: {1}" -f $clock.Elapsed.TotalSeconds, $(if ($ready) { 'its tabs are there' } else { 'they never came' }))
        Start-Sleep -Milliseconds 1500
    }
}
function Restart-With([string]$Id) { Stop-Pane; Set-Choice $Id; Start-PaneReady }

# The Projects group's shown pin: which tab is selected, or '' when the group is collapsed.
function Projects-Pin { (@(Get-PaneTexts | Where-Object { $pins -contains $_.Name } | ForEach-Object { $_.Name }) -join ' | ') }
function Clients-Open { [bool](@(Get-PaneTexts | Where-Object { $_.Name -eq 'Contract' }).Count) }
function Prompt-Open([string]$InputName) { [bool](Find-InPane $InputName 1) }

# Two presses and releases with a chosen gap, so the pair is a double-click to Windows. The kit's
# Invoke-Click waits too long between calls to make one.
function Invoke-DoubleClick([int]$X, [int]$Y, [int]$GapMs = 60) {
    [void][QpIn]::SetCursorPos($X, $Y); Start-Sleep -Milliseconds 150
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds $GapMs
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 1200
}
function DoubleClick-Pane([string]$Name, [int]$GapMs = 60) {
    $el = Find-InPane $Name 3
    if (-not $el) { Note "not found in pane: $Name"; return $false }
    $p = Center-Of $el
    Invoke-DoubleClick $p[0] $p[1] $GapMs
    return $true
}
function Cancel-Prompt {
    if (Find-InPane 'Cancel' 1) { [void](Click-Pane 'Cancel'); Start-Sleep -Milliseconds 800 }
}
function Click-Tab([string]$Name) { [void](Click-Pane $Name); Start-Sleep -Milliseconds 1200 }

Stop-Pane
Build-World
Set-Choice $null
Start-PaneReady
Save-ExplorerWindow 'headerdc-00-start'

'== 1. default (Expand or collapse): a tab in an open group =='
Check 'the group starts open on Apollo' ((Projects-Pin) -eq 'Atlas') (Projects-Pin)
Check 'double-click Borealis' (DoubleClick-Pane 'Borealis')
Check '  no rename prompt' (-not (Prompt-Open 'New tab name'))
Check '  the group is collapsed' ((Projects-Pin) -eq '') (Projects-Pin)
Check '  the tab row stays' ([bool](Find-InPane 'Docs' 2))
Save-ExplorerWindow 'headerdc-01-collapsed'

'== 2. default: a tab in a collapsed group =='
Check 'double-click Docs' (DoubleClick-Pane 'Docs')
Check '  no rename prompt' (-not (Prompt-Open 'New tab name'))
Check '  the group is open on Docs' ((Projects-Pin) -eq 'Dossier') (Projects-Pin)

'== 3. default: a single-tab header, a fast pair and a slow pair =='
Check 'Clients starts open' (Clients-Open)
Check 'double-click CLIENTS' (DoubleClick-Pane 'CLIENTS' 60)
Check '  no rename prompt' (-not (Prompt-Open 'New group name'))
Check '  Clients is collapsed' (-not (Clients-Open))
Check 'double-click CLIENTS with a 300 ms gap' (DoubleClick-Pane 'CLIENTS' 300)
Start-Sleep -Milliseconds 500
Check '  Clients is open again, toggled once' (Clients-Open)
Cancel-Prompt

'== 4. the multi-tab arrow toggles once on a double-click =='
$first = @(Get-PaneTexts | Where-Object { $_.Name -eq 'Apollo' }) | Select-Object -First 1
$wasOpen = (Projects-Pin) -ne ''
if ($first) {
    $el = Find-InPane 'Apollo' 2
    $r = $el.Current.BoundingRectangle
    Invoke-DoubleClick ([int]($r.X - 14)) ([int]($r.Y + $r.Height / 2)) 60
    $nowOpen = (Projects-Pin) -ne ''
    Check '  the group changed state once' ($nowOpen -ne $wasOpen) ("open before: $wasOpen, after: $nowOpen")
    if (-not $nowOpen) { Click-Tab 'Docs' }
} else { Check 'Apollo found' $false }

'== 5. the tab menu offers Collapse group, worded from the state =='
Check 'the group is open' ((Projects-Pin) -ne '') (Projects-Pin)
Check 'right-click Borealis' (Click-Pane 'Borealis' -Right)
Start-Sleep -Milliseconds 800
Check '  the menu says Collapse group' ([bool](Find-Element 'Collapse group' 2))
if (Find-Element 'Collapse group' 1) { [void](Invoke-ClickName 'Collapse group'); Start-Sleep -Milliseconds 1000 }
Check '  the group is collapsed' ((Projects-Pin) -eq '') (Projects-Pin)
Check 'right-click Borealis again' (Click-Pane 'Borealis' -Right)
Start-Sleep -Milliseconds 800
Check '  the menu now says Expand group' ([bool](Find-Element 'Expand group' 2))
if (Find-Element 'Expand group' 1) { [void](Invoke-ClickName 'Expand group'); Start-Sleep -Milliseconds 1000 }
Close-AllMenus
Check '  the group is open again' ((Projects-Pin) -ne '') (Projects-Pin)

'== 6. Rename: a tab =='
Restart-With 'rename'
Check 'double-click Borealis' (DoubleClick-Pane 'Borealis')
Check '  the rename prompt opens' (Prompt-Open 'New tab name')
Save-ExplorerWindow 'headerdc-02-rename-prompt'
Cancel-Prompt
Check '  Cancel closes it' (-not (Prompt-Open 'New tab name'))
Check '  the group stays open on Borealis' ((Projects-Pin) -eq 'Beacon') (Projects-Pin)

'== 7. Rename: a collapsed single-tab group keeps its state through a rename =='
Check 'click CLIENTS to collapse it' (Click-Pane 'CLIENTS')
Start-Sleep -Milliseconds 1200
Check '  Clients is collapsed' (-not (Clients-Open))
Check 'double-click CLIENTS' (DoubleClick-Pane 'CLIENTS' 60)
Check '  the rename prompt opens' (Prompt-Open 'New group name')
[System.Windows.Forms.SendKeys]::SendWait('^a'); Start-Sleep -Milliseconds 200
[System.Windows.Forms.SendKeys]::SendWait('Partners{ENTER}'); Start-Sleep -Seconds 3
Check '  the group folder is renamed' (Test-Path "$script:GroupsDir\02_Partners") ((Get-ChildItem $script:GroupsDir -Directory | ForEach-Object { $_.Name }) -join ' | ')
Check '  the renamed group is still collapsed' (-not (Clients-Open))
Stop-Pane; Start-PaneReady
# The pane must be there, or "no Contract row" would also be true of a pane that never came.
Check '  and still collapsed after a restart' ([bool](Find-InPane 'Borealis' 2) -and -not (Clients-Open))

'== 8. Rename: a double press on the header''s "+" never renames =='
$plus = Find-InPane 'Add to "Partners"' 3
if ($plus) {
    $p = Center-Of $plus
    Invoke-DoubleClick $p[0] $p[1] 60
    Check '  no rename prompt' (-not (Prompt-Open 'New group name'))
    Cancel-Prompt
    Close-AllMenus
    Close-Menu; Start-Sleep -Milliseconds 600
    Check '  the group did not open' (-not (Clients-Open))
} else { Check 'the "+" of Partners found' $false }

'== 9. Do nothing: a tab in a collapsed group only selects it =='
Restart-With 'none'
$el = Find-InPane 'Apollo' 2
if ($el) {
    $r = $el.Current.BoundingRectangle
    Invoke-Click ([int]($r.X - 14)) ([int]($r.Y + $r.Height / 2)); Start-Sleep -Milliseconds 1000
}
Check 'the group is collapsed' ((Projects-Pin) -eq '') (Projects-Pin)
Check 'double-click Docs' (DoubleClick-Pane 'Docs')
Check '  no rename prompt' (-not (Prompt-Open 'New tab name'))
Check '  the group is open on Docs' ((Projects-Pin) -eq 'Dossier') (Projects-Pin)
Check 'double-click Docs again' (DoubleClick-Pane 'Docs')
Check '  it stays open' ((Projects-Pin) -eq 'Dossier') (Projects-Pin)

'== 10. a press, a drag and a drop never count as a double-click =='
Restart-With $null
Click-Tab 'Apollo'
# Found after the click, because a click on a tab rebuilds the row and an element found before it is gone.
$a = Find-InPane 'Apollo' 2; $d = Find-InPane 'Docs' 2
if ($a -and $d) {
    $pa = Center-Of $a; $pd = Center-Of $d
    Invoke-Drag $pa[0] $pa[1] ($pd[0] + 20) $pa[1]
    # Invoke-Drag ends 700 ms after the drop; press once more on the dropped tab at once.
    $moved = Find-InPane 'Apollo' 2
    if ($moved) { $pm = Center-Of $moved; Invoke-DoubleClick $pm[0] $pm[1] 2000 }
    $order = Join-Order @(Get-ChildItem $projects -Directory | Sort-Object Name | ForEach-Object { $_.Name -replace '^\d+_', '' })
    Check '  the drag moved Apollo last' ($order -eq 'Borealis | Docs | Apollo') $order
    Check '  no rename prompt' (-not (Prompt-Open 'New tab name'))
    Check '  the group is still open on Apollo' ((Projects-Pin) -eq 'Atlas') (Projects-Pin)
} else { Check 'Apollo and Docs found' $false }

Set-Choice $null
Save-ExplorerWindow 'headerdc-03-end'
Write-Result
