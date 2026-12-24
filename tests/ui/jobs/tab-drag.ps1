# Suite job: reordering a group's tabs by drag (#333). A tab moved right lands where the marker showed,
# the selected tab stays selected through a reorder, and a tab dropped on its own place changes nothing.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name tabdrag -File tests\ui\jobs\tab-drag.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

$tabs = 'Alpha', 'Bravo', 'Charlie'
$pins = 'Apple', 'Banana', 'Cherry'
$groupDir = "$script:GroupsDir\01_Tablab"
$t0 = [datetime]'2026-11-01 09:00'

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    for ($i = 0; $i -lt 3; $i++) {
        [void](New-PinAt ("$groupDir\0{0}_{1}" -f ($i + 1), $tabs[$i]) 1 $pins[$i] $t0)
    }
}
# The tab labels in the pane, left to right. The placeholder shown during a drag is skipped by taking
# the first label of each name.
function Tab-Labels {
    $seen = @{}; $list = @()
    foreach ($t in (Get-PaneTexts | Where-Object { $tabs -contains $_.Name } | Sort-Object X)) {
        if (-not $seen.ContainsKey($t.Name)) { $seen[$t.Name] = 1; $list += $t }
    }
    $list
}
function Shown-Order { Join-Order @(Tab-Labels | ForEach-Object { $_.Name }) }
function Stored-Order { Join-Order @(Get-ChildItem $groupDir -Directory | Sort-Object Name | ForEach-Object { $_.Name -replace '^\d+_', '' }) }
# The selected tab, read from the one pin the pane shows under the tab row.
function Shown-Pin { Join-Order @(Get-PaneTexts | Where-Object { $pins -contains $_.Name } | ForEach-Object { $_.Name }) }
function Label([string]$Name) { Tab-Labels | Where-Object { $_.Name -eq $Name } | Select-Object -First 1 }
function Mid([string]$Name) {
    $el = Find-InPane $Name 3
    if (-not $el) { return $null }
    Center-Of $el
}

# How many labels carry a name, or -1 when UI Automation does not answer. During a drag the pane's
# thread is inside DoDragDrop, and a FindAll can time out; on 4.6.0 three samples of sixteen did.
function Count-Labels([string]$Name) {
    try { @(Get-PaneTexts | Where-Object { $_.Name -eq $Name }).Count } catch { -1 }
}

# A drag that also counts, at each step, how many labels carry the dragged tab's name. Two means the
# placeholder is showing beside the tab itself.
function Drag-Counting([string]$Name, [int]$X1, [int]$Y1, [int]$X2, [int]$Y2) {
    $counts = @()
    [void][QpIn]::SetCursorPos($X1, $Y1); Start-Sleep -Milliseconds 200
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 250
    $steps = 16
    for ($i = 1; $i -le $steps; $i++) {
        [void][QpIn]::SetCursorPos([int]($X1 + ($X2 - $X1) * $i / $steps), [int]($Y1 + ($Y2 - $Y1) * $i / $steps))
        Start-Sleep -Milliseconds 90
        # A query sent after the first move alone usually gets no answer until the mouse moves again, and this
        # script waits for it. That cost a minute, until the query timed out, and gave a freeze line (#375).
        if ($i -eq 1) { continue }
        $counts += Count-Labels $Name
    }
    Start-Sleep -Milliseconds 300
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Seconds 2
    $counts
}
# Press on a tab, move along the row to another tab, then down onto a pin row, and hold there.
# Returns the dragged tab's label count over the row and over the pin; the drop on the pin does nothing.
function Drag-OffTheRow([string]$Name, [int[]]$From, [int[]]$Along, [int[]]$Down) {
    [void][QpIn]::SetCursorPos($From[0], $From[1]); Start-Sleep -Milliseconds 200
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 250
    for ($i = 1; $i -le 10; $i++) {
        [void][QpIn]::SetCursorPos([int]($From[0] + ($Along[0] - $From[0]) * $i / 10), $From[1]); Start-Sleep -Milliseconds 60
    }
    Start-Sleep -Milliseconds 500
    $over = Count-Labels $Name
    for ($i = 1; $i -le 10; $i++) {
        [void][QpIn]::SetCursorPos([int]($Along[0] + ($Down[0] - $Along[0]) * $i / 10), [int]($Along[1] + ($Down[1] - $Along[1]) * $i / 10)); Start-Sleep -Milliseconds 60
    }
    Start-Sleep -Milliseconds 800
    $off = Count-Labels $Name
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Seconds 2
    @($over, $off)
}

Stop-Pane
Build-World
Start-Pane -Shows 'Alpha'
Save-ExplorerWindow 'tabdrag-00-start'

'== 1. start =='
Check 'tabs start in stored order' ((Shown-Order) -eq 'Alpha | Bravo | Charlie') (Shown-Order)
Check 'the first tab is selected' ((Shown-Pin) -eq 'Apple') (Shown-Pin)

'== 2. drag the first tab right, between the second and third =='
$a = Mid 'Alpha'; $b = Mid 'Bravo'; $c = Mid 'Charlie'
if ($a -and $b -and $c) {
    $x = [int](($b[0] + $c[0]) / 2)
    $counts = Drag-Counting 'Alpha' $a[0] $a[1] $x $a[1]
    # The first samples fall before the drag starts. On 4.6.0 the marker blinked: counts 2,2,2,2,1,2,1,1,1,2.
    $after = @($counts | Select-Object -Skip 3 | Where-Object { $_ -ge 0 })
    $shown = @($after | Where-Object { $_ -ge 2 }).Count
    Note ("placeholder shown in {0} of the last {1} answered drag samples (counts: {2})" -f $shown, $after.Count, ($counts -join ','))
    Check 'the marker stays shown while the tab crosses the row' ($after.Count -ge 6 -and $shown -eq $after.Count) ("{0} of {1}" -f $shown, $after.Count)
    Check 'Alpha lands between Bravo and Charlie' ((Shown-Order) -eq 'Bravo | Alpha | Charlie') (Shown-Order)
    Check 'the folders on disk follow' ((Stored-Order) -eq 'Bravo | Alpha | Charlie') (Stored-Order)
    Check 'Alpha is still the selected tab' ((Shown-Pin) -eq 'Apple') (Shown-Pin)
} else { Check 'tab labels found' $false 'a tab label is missing' }
Save-ExplorerWindow 'tabdrag-01-moved-right'

'== 3. select the last tab, then drag it to the front =='
Check 'click Charlie' (Click-Pane 'Charlie')
Start-Sleep -Seconds 1
Check 'Charlie is selected' ((Shown-Pin) -eq 'Cherry') (Shown-Pin)
$c = Mid 'Charlie'; $first = @(Tab-Labels)[0]
if ($c -and $first) {
    Invoke-Drag $c[0] $c[1] ([int]$first.X + 2) $c[1]
    Start-Sleep -Seconds 1
    Check 'Charlie is first' ((Shown-Order) -eq 'Charlie | Bravo | Alpha') (Shown-Order)
    Check 'Charlie is still the selected tab' ((Shown-Pin) -eq 'Cherry') (Shown-Pin)
} else { Check 'tab labels found' $false 'a tab label is missing' }
Save-ExplorerWindow 'tabdrag-02-moved-left'

'== 4. a tab dropped on its own place changes nothing =='
$before = Get-ChildItem $groupDir -Directory | Sort-Object Name | ForEach-Object { $_.Name }
$bv = Find-InPane 'Bravo' 3
if ($bv) {
    $r = $bv.Current.BoundingRectangle
    Invoke-Drag ([int]($r.X + 2)) ([int]($r.Y + $r.Height / 2)) ([int]($r.Right - 2)) ([int]($r.Y + $r.Height / 2))
    Start-Sleep -Seconds 1
    $now = Get-ChildItem $groupDir -Directory | Sort-Object Name | ForEach-Object { $_.Name }
    Check 'the order is unchanged' ((Shown-Order) -eq 'Charlie | Bravo | Alpha') (Shown-Order)
    Check 'no tab folder was renamed' (($now -join '|') -eq ($before -join '|')) ($now -join ' | ')
    Check 'Charlie is still selected' ((Shown-Pin) -eq 'Cherry') (Shown-Pin)
} else { Check 'Bravo found' $false }

'== 4b. a tab dragged off the row, onto a pin, shows no marker and changes nothing =='
$bv = Mid 'Bravo'; $al = Mid 'Alpha'; $pin = Mid 'Cherry'
if ($bv -and $al -and $pin) {
    $n = Drag-OffTheRow 'Bravo' $bv $al $pin
    Check 'over the row, the marker shows beside the tab' ($n[0] -ge 2) ("Bravo labels over the row: " + $n[0])
    Check 'over a pin, the marker is gone' ($n[1] -eq 1) ("Bravo labels over the pin: " + $n[1])
    Check 'the order is unchanged' ((Shown-Order) -eq 'Charlie | Bravo | Alpha') (Shown-Order)
} else { Check 'Bravo, Alpha and Cherry found' $false }

'== 5. restart keeps the order =='
Stop-Pane; Start-Pane -Shows 'Alpha'
Check 'order after a restart' ((Shown-Order) -eq 'Charlie | Bravo | Alpha') (Shown-Order)
Save-ExplorerWindow 'tabdrag-03-after-restart'

"RESULT: fails=$script:fails"
