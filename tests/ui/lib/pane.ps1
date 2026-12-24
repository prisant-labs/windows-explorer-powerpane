# Shared helpers for the pin, profile and click-action suite jobs (first written for #241 to #243). Runs INSIDE Windows Sandbox (Windows PowerShell 5.1).
# sandbox\start.ps1 (or ci\run-on-runner.ps1) stages this file in C:\PowerPaneIO\lib, and each job dot-sources
# C:\PowerPaneIO\lib\pane.ps1 after C:\PowerPaneKit\helpers.ps1.
$script:fails = 0
$script:Exe = 'C:\PowerPane\PowerPane.exe'
$script:GroupsDir = Join-Path $env:APPDATA 'PowerPane\Groups'
$script:Wsh = New-Object -ComObject WScript.Shell

function Check([string]$What, [bool]$Ok, [string]$Detail) {
    $state = 'FAIL'; if ($Ok) { $state = 'PASS' } else { $script:fails++ }
    if ($Detail) { '{0}  {1}  ({2})' -f $state, $What, $Detail } else { '{0}  {1}' -f $state, $What }
}
function Note([string]$Text) { Write-Host "NOTE  $Text" }

function Wait-Gone([string]$Process = 'PowerPane', [int]$Sec = 20) {
    $deadline = (Get-Date).AddSeconds($Sec)
    while (@(Get-Process $Process -ErrorAction SilentlyContinue).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
}
function Stop-Pane { Start-Process $script:Exe -ArgumentList '--exit' -Wait; Wait-Gone }
# Starts the app, waits the fixed time that a quiet PC needs, and then waits until the pane shows $Shows,
# because a busy PC needs longer (kit\wait-pane.ps1).
function Start-Pane([int]$Settle = 8, [string]$Shows = 'Settings') {
    Start-Process $script:Exe; Start-Sleep -Seconds $Settle
    Set-ExplorerMaximized; Start-Sleep -Seconds 2
    Wait-PaneShown $Shows
}

# Find a UI Automation element owned by a PowerPane process (the pane, its menus, its prompts, the picker).
function Find-InPane([string]$Name, [int]$TimeoutSec = 5) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
            $c = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name, ([System.Windows.Automation.PropertyConditionFlags]::IgnoreCase)),
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
            $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
            if ($el) { return $el }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}
function Click-Element($el, [switch]$Right) {
    $r = $el.Current.BoundingRectangle
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right:$Right
}
function Click-Pane([string]$Name, [switch]$Right, [int]$TimeoutSec = 5) {
    $el = Find-InPane $Name $TimeoutSec
    if (-not $el) { Write-Host "NOTE  not found in pane: $Name"; return $false }
    Click-Element $el -Right:$Right
    Start-Sleep -Milliseconds 500
    return $true
}
function Has-Pane([string]$Name, [int]$TimeoutSec = 3) { [bool](Find-InPane $Name $TimeoutSec) }

# All Text element names owned by PowerPane, as name/x/y, top to bottom.
function Get-PaneTexts {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $out = @()
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            if ($el.Current.ControlType.ProgrammaticName -ne 'ControlType.Text') { continue }
            $r = $el.Current.BoundingRectangle
            if ($el.Current.Name) { $x = if ([double]::IsInfinity($r.X)) { -1 } else { [int]$r.X }; $y = if ([double]::IsInfinity($r.Y)) { -1 } else { [int]$r.Y }; $out += [pscustomobject]@{ Name = $el.Current.Name; X = $x; Y = $y } }
        }
    }
    $out | Sort-Object Y, X
}
# The pane rows (top to bottom) whose names are in $Known. First match per name only.
function Get-RowOrder([string[]]$Known) {
    $seen = @{}; $list = @()
    foreach ($t in (Get-PaneTexts)) {
        if (($Known -contains $t.Name) -and -not $seen.ContainsKey($t.Name)) { $seen[$t.Name] = 1; $list += $t.Name }
    }
    $list
}
function Join-Order([string[]]$Names) { ($Names -join ' | ') }

# A shortcut to an invented folder, stored as NNN_Name.lnk in a tab folder, with a chosen creation time.
function New-PinAt([string]$Dir, [int]$Index, [string]$Name, [datetime]$Created) {
    New-Item -ItemType Directory -Force $Dir | Out-Null
    $target = "C:\Demo\Sort\$Name"
    New-Item -ItemType Directory -Force $target | Out-Null
    $path = Join-Path $Dir ('{0:000}_{1}.lnk' -f $Index, $Name)
    $lnk = $script:Wsh.CreateShortcut($path); $lnk.TargetPath = $target; $lnk.Save()
    (Get-Item $path).CreationTimeUtc = $Created.ToUniversalTime()
    $path
}
function Get-StoredOrder([string]$TabDir) {
    @(Get-ChildItem $TabDir -Filter *.lnk -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { ($_.BaseName -replace '^\d+_', '') })
}
function Get-Marker([string]$TabDir) {
    $p = Join-Path $TabDir '.pane-sort'
    if ([IO.File]::Exists($p)) { (Get-Content -LiteralPath $p -Raw).Trim() } else { $null }
}
function Get-ToggleState([string]$Name) {
    $el = Find-InPane $Name 3
    if (-not $el) { return 'missing' }
    try { return $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState.ToString() }
    catch { return 'no-toggle-pattern' }
}
# Close any open PowerPane menu. Escape does not reach it (the menu belongs to PowerPane's thread), so click the title strip.
function Close-AllMenus {
    for ($i = 0; $i -lt 3; $i++) {
        if (-not (Find-Element 'Sort pins' 1) -and -not (Find-Element 'Rename tab' 1) -and -not (Find-Element 'Move up' 1) -and -not (Find-Element 'Delete group' 1)) { return }
        Close-Menu; Start-Sleep -Milliseconds 500
    }
}
# Press-drag-release with intermediate moves, for a real drag-and-drop gesture.
function Invoke-Drag([int]$X1, [int]$Y1, [int]$X2, [int]$Y2) {
    [void][QpIn]::SetCursorPos($X1, $Y1); Start-Sleep -Milliseconds 200
    [QpIn]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 250
    $steps = 14
    for ($i = 1; $i -le $steps; $i++) {
        [void][QpIn]::SetCursorPos([int]($X1 + ($X2 - $X1) * $i / $steps), [int]($Y1 + ($Y2 - $Y1) * $i / $steps)); Start-Sleep -Milliseconds 60
    }
    Start-Sleep -Milliseconds 300
    [QpIn]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 700
}
function Center-Of($el) { $r = $el.Current.BoundingRectangle; @([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) }
# Invoke-ClickName once printed "not found" to the output stream, which turned its result into an
# array. It now writes its notes to the host; this wrapper still returns exactly one boolean.
function Click-Name([string]$Name, [switch]$Right) {
    $r = @(Invoke-ClickName $Name -Right:$Right)
    [bool]($r[-1] -eq $true)
}

# ---- Explorer's own UI (the file list, its menus), scoped to the Explorer process so that the pane's
# ---- Recent rows, which can carry the same names, are never matched.
function Get-ExplorerPid {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ClassNameProperty), 'CabinetWClass'
    $w = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $c)
    if ($w) { return $w.Current.ProcessId }
    return 0
}
function Find-InExplorer([string]$Name, [int]$TimeoutSec = 5) {
    # Explorer's XAML-hosted file list reports process id 0, so "Explorer's" means "not PowerPane's".
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    do {
        $mine = @(Get-Process PowerPane -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
            if ($mine -notcontains $el.Current.ProcessId) { return $el }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

# Number of PowerPane-owned elements with this exact name (a cheap probe for "did a row appear").
function Count-PaneName([string]$Name) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $n = 0
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name),
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
        $n += $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c).Count
    }
    $n
}

# Count only the elements with this name that are on screen: a rectangle that is not empty and not
# off screen. On the runner, a check that counted every element once found one more pin mark than
# the pane showed (run 46361017044). Each element that is not shown is noted with its top-level
# window, so a later run can say where it lives.
function Count-ShownPaneName([string]$Name) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $n = 0
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name),
            (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
        foreach ($el in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            $r = $el.Current.BoundingRectangle
            if (-not $el.Current.IsOffscreen -and -not $r.IsEmpty -and $r.Width -gt 0 -and $r.Height -gt 0) { $n++; continue }
            $top = $el; $parent = $walker.GetParent($top)
            while ($parent -and -not [System.Windows.Automation.Automation]::Compare($parent, $root)) { $top = $parent; $parent = $walker.GetParent($top) }
            Write-Host ("NOTE  '{0}' not shown: rect {1}, offscreen {2}, top-level window '{3}' class {4} hwnd {5}" -f $Name, $r, $el.Current.IsOffscreen, $top.Current.Name, $top.Current.ClassName, $top.Current.NativeWindowHandle)
        }
    }
    $n
}
