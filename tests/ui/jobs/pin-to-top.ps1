# #301 Pin to top: Sandbox checks on the feat/pin-to-top-301 build.
# Host steps: start.ps1 -Exe <worktree exe>; start.ps1 stages lib\pane.ps1 for the job; then
#   pwsh -File tests\ui\sandbox\job.ps1 -Name pin301 -File tests\ui\jobs\pin-to-top.ps1 -TimeoutSec 600
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

$t0 = [datetime]'2026-11-01 09:00'
$work = 'Zephyr', 'Mango', 'Apollo', 'Delta', 'Kilo', 'Bravo'
$workDir = "$script:GroupsDir\01_Pinlab\01_Work"

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    # Stored order Zephyr, Mango, Apollo, Delta, Kilo, each a day newer than the last.
    [void](New-PinAt $workDir 1 'Zephyr' $t0)
    [void](New-PinAt $workDir 2 'Mango' $t0.AddDays(1))
    [void](New-PinAt $workDir 3 'Apollo' $t0.AddDays(2))
    [void](New-PinAt $workDir 4 'Delta' $t0.AddDays(3))
    [void](New-PinAt $workDir 5 'Kilo' $t0.AddDays(4))
    [void](New-PinAt "$script:GroupsDir\01_Pinlab\02_Other" 1 'Foxtrot' $t0)
    [void](New-PinAt "$script:GroupsDir\02_Elsewhere\01_Main" 1 'Juliet' $t0)
}
function Order { Join-Order (Get-RowOrder $work) }
function Flagged { @(Get-ChildItem $workDir -Filter *.lnk | Where-Object { $_.BaseName -match '^\d+!_' } | Sort-Object Name | ForEach-Object { $_.BaseName -replace '^\d+!_', '' }) -join ' | ' }
function Pin-Menu([string]$Pin, [string]$Item) {
    $ok = Click-Pane $Pin -Right
    if ($ok) { Start-Sleep -Milliseconds 600; $ok = Click-Name $Item }
    Start-Sleep -Seconds 2
    $ok
}
function Sort-Tab([string]$Item) {
    [void](Click-Pane 'Work' -Right); Start-Sleep -Milliseconds 600
    [void](Click-Name 'Sort pins'); Start-Sleep -Milliseconds 800
    $ok = Click-Name $Item
    Start-Sleep -Seconds 2
    $ok
}
# A menu item by name, so a group header with the same name in the pane is never clicked instead.
function Click-MenuItem([string]$Name, [int]$TimeoutSec = 4) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            if ($el.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem') { Click-Element $el; Start-Sleep -Milliseconds 500; return $true }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    Write-Host "NOTE  menu item not found: $Name"
    return $false
}

Stop-Pane
Build-World
Start-Pane -Shows 'Zephyr'
Save-ExplorerWindow 'p301-00-start'

'== 1. Pin to top on a Manual tab =='
Check 'stored order at start' ((Order) -eq 'Zephyr | Mango | Apollo | Delta | Kilo') (Order)
[void](Click-Pane 'Kilo' -Right); Start-Sleep -Milliseconds 600
Check 'an ordinary pin offers Pin to top' ([bool](Find-Element 'Pin to top' 2))
Check 'and not Unpin from top' (-not (Find-Element 'Unpin from top' 1))
Save-ExplorerWindow 'p301-01-menu-pin-to-top'
Check 'choose Pin to top on Kilo' (Click-Name 'Pin to top')
Start-Sleep -Seconds 2
Check 'Kilo is first' ((Order) -eq 'Kilo | Zephyr | Mango | Apollo | Delta') (Order)
Check 'Kilo''s file carries the flag' (Test-Path "$workDir\005!_Kilo.lnk")
$marks = Count-ShownPaneName 'Pinned to top'
Check 'one pin mark is shown' ($marks -eq 1) ("marks: $marks")
Check 'choose Pin to top on Mango' (Pin-Menu 'Mango' 'Pin to top')
Check 'pinned pins keep stored order among themselves' ((Order) -eq 'Mango | Kilo | Zephyr | Apollo | Delta') (Order)
$marks = Count-ShownPaneName 'Pinned to top'
Check 'two pin marks are shown' ($marks -eq 2) ("marks: $marks")
$mark = Find-InPane 'Pinned to top' 2; $kilo = Find-InPane 'Kilo' 2
if ($mark -and $kilo) {
    Check 'the mark sits to the right of the name' ($mark.Current.BoundingRectangle.X -gt $kilo.Current.BoundingRectangle.Right) ("mark x " + [int]$mark.Current.BoundingRectangle.X + ", name right " + [int]$kilo.Current.BoundingRectangle.Right)
}
[void](Click-Pane 'Kilo' -Right); Start-Sleep -Milliseconds 600
Check 'a pinned pin offers Unpin from top' ([bool](Find-Element 'Unpin from top' 2))
Save-ExplorerWindow 'p301-02-two-pinned-menu'
Close-AllMenus

'== 2. the band survives each sort mode =='
Check 'choose A to Z (keep sorted)' (Sort-Tab 'A to Z (keep sorted)')
Check 'A to Z: pinned A to Z, then the rest A to Z' ((Order) -eq 'Kilo | Mango | Apollo | Delta | Zephyr') (Order)
Check 'choose Recently added (keep sorted)' (Sort-Tab 'Recently added (keep sorted)')
Check 'Recent: pinned newest first, then the rest newest first' ((Order) -eq 'Kilo | Mango | Delta | Apollo | Zephyr') (Order)
Save-ExplorerWindow 'p301-03-recent-with-band'

'== 3. a shortcut written straight into the folder, as the verb does, lands below the band =='
[void](New-PinAt $workDir 6 'Bravo' (Get-Date))
Start-Sleep -Seconds 3
Check 'Bravo, the newest, is first below the band' ((Order) -eq 'Kilo | Mango | Bravo | Delta | Apollo | Zephyr') (Order)

'== 4. Unpin from top keeps the sort marker =='
Check 'choose Unpin from top on Mango' (Pin-Menu 'Mango' 'Unpin from top')
Check 'Mango goes back among the rest, by date' ((Order) -eq 'Kilo | Bravo | Delta | Apollo | Mango | Zephyr') (Order)
Check 'the tab is still Recently added' ((Get-Marker $workDir) -eq 'recent') ("marker: " + (Get-Marker $workDir))

'== 5. Manual order freezes the order and keeps the flag =='
Check 'choose Manual order' (Sort-Tab 'Manual order')
Check 'nothing moved' ((Order) -eq 'Kilo | Bravo | Delta | Apollo | Mango | Zephyr') (Order)
Check 'no marker' ($null -eq (Get-Marker $workDir))
Check 'only Kilo is flagged' ((Flagged) -eq 'Kilo') (Flagged)

'== 6. Move up and Move down never cross the band edge =='
Check 'Move up on Bravo, the first ordinary pin' (Pin-Menu 'Bravo' 'Move up')
Check 'Move down on Kilo, the last pinned pin' (Pin-Menu 'Kilo' 'Move down')
Check 'neither moved' ((Order) -eq 'Kilo | Bravo | Delta | Apollo | Mango | Zephyr') (Order)
Check 'still only Kilo is flagged' ((Flagged) -eq 'Kilo') (Flagged)

'== 7. a drag into the band pins, a drag out unpins =='
$from = Find-InPane 'Delta' 3; $to = Find-InPane 'Kilo' 3
if ($from -and $to) {
    $f = Center-Of $from; $r = $to.Current.BoundingRectangle
    Invoke-Drag $f[0] $f[1] ([int]($r.X + 10)) ([int]($r.Y + 3))   # the line above Kilo
    Start-Sleep -Seconds 2
}
Check 'Delta dropped above Kilo is first' ((Order) -eq 'Delta | Kilo | Bravo | Apollo | Mango | Zephyr') (Order)
Check 'Delta and Kilo are flagged' ((Flagged) -eq 'Delta | Kilo') (Flagged)
$from = Find-InPane 'Kilo' 3; $to = Find-InPane 'Mango' 3
if ($from -and $to) {
    $f = Center-Of $from; $r = $to.Current.BoundingRectangle
    Invoke-Drag $f[0] $f[1] ([int]($r.X + 10)) ([int]($r.Y + 3))   # the line above Mango
    Start-Sleep -Seconds 2
}
Check 'Kilo dropped below the band lands there' ((Order) -eq 'Delta | Bravo | Apollo | Kilo | Mango | Zephyr') (Order)
Check 'only Delta is flagged now' ((Flagged) -eq 'Delta') (Flagged)
Save-ExplorerWindow 'p301-04-after-drags'

'== 8. a pinned pin moved to another group arrives unpinned =='
[void](Click-Pane 'Delta' -Right); Start-Sleep -Milliseconds 600
# Open the submenu through UI Automation, because a click on a submenu header does not always open it.
$moveTo = $null
foreach ($el in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Move to group'))) {
    if ($el.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem') { $moveTo = $el; break }
}
if ($moveTo) {
    try { $moveTo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand() } catch { Note "expand failed: $_" }
    Start-Sleep -Milliseconds 800
}
Save-ExplorerWindow 'p301-04b-move-to-group'
Check 'choose the Elsewhere group, shown as Main' (Click-MenuItem 'Main')
Start-Sleep -Seconds 2
$dest = @(Get-ChildItem "$script:GroupsDir\02_Elsewhere\01_Main" -Filter *.lnk | Sort-Object Name | ForEach-Object { $_.Name })
Check 'Delta arrived as an ordinary pin' (($dest -join ' | ') -eq '001_Juliet.lnk | 002_Delta.lnk') ($dest -join ' | ')
Check 'no pin mark is left' ((Count-PaneName 'Pinned to top') -eq 0) ("marks: " + (Count-PaneName 'Pinned to top'))

'== 9. restart keeps a flag =='
Check 'choose Pin to top on Zephyr' (Pin-Menu 'Zephyr' 'Pin to top')
Stop-Pane; Start-Pane -Shows 'Zephyr'
Check 'Zephyr is still first after a restart (Delta, below, is in Elsewhere)' ((Order) -eq 'Zephyr | Bravo | Apollo | Kilo | Mango | Delta') (Order)
Save-ExplorerWindow 'p301-05-after-restart'

"RESULT: fails=$script:fails"
