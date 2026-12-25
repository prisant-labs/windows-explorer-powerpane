# Suite job: moving and copying one tab to another profile from the tab's menu (#341). A move takes the
# tab out of its group and makes it a group of its own in the other profile, with its pins in order; a
# copy leaves the tab in place; the other profile shows both after a switch.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name tab2prof -File tests\ui\jobs\tab-to-profile.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

$settingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'
$tabs = 'Alpha', 'Bravo', 'Charlie'
$groupDir = "$script:GroupsDir\01_Tablab"
$homeRoot = Join-Path $env:APPDATA 'PowerPane\Profiles\Labhome\Groups'
$t0 = [datetime]'2026-11-01 09:00'

function Build-World {
    foreach ($d in @($script:GroupsDir, (Split-Path $homeRoot))) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
    [void](New-PinAt "$groupDir\01_Alpha" 1 'Apple' $t0)
    [void](New-PinAt "$groupDir\02_Bravo" 1 'Banana' $t0)
    [void](New-PinAt "$groupDir\02_Bravo" 2 'Blueberry' $t0)
    [void](New-PinAt "$groupDir\03_Charlie" 1 'Cherry' $t0)
}

# Two profiles: Labwork keeps the demo groups folder, Labhome starts empty.
function Set-Profiles([int]$Active) {
    $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $list = @(
        [pscustomobject][ordered]@{ name = 'Labwork'; groupsPath = '%APPDATA%\PowerPane\Groups'; recentsMaxCount = 15; sidebarWidthPx = 220 },
        [pscustomobject][ordered]@{ name = 'Labhome'; groupsPath = '%APPDATA%\PowerPane\Profiles\Labhome\Groups'; recentsMaxCount = 15; sidebarWidthPx = 220 }
    )
    foreach ($kv in @(@('profiles', $list), @('activeProfile', $Active))) {
        if ($s.PSObject.Properties[$kv[0]]) { $s.($kv[0]) = $kv[1] } else { $s | Add-Member -NotePropertyName $kv[0] -NotePropertyValue $kv[1] }
    }
    [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}

# The tab labels in the pane, left to right, first label of each name.
function Shown-Tabs {
    $seen = @{}; $list = @()
    foreach ($t in (Get-PaneTexts | Where-Object { $tabs -contains $_.Name } | Sort-Object X)) {
        if (-not $seen.ContainsKey($t.Name)) { $seen[$t.Name] = 1; $list += $t.Name }
    }
    Join-Order $list
}
function Stored-Tabs([string]$Dir) { Join-Order @(Get-ChildItem $Dir -Directory -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.Name }) }
function Stored-Pins([string]$Dir) { Join-Order @(Get-ChildItem $Dir -Filter *.lnk -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.Name }) }

# A menu item by name, so a tab or pin in the pane with the same name is never clicked instead.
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
# Opens a submenu through UI Automation, because a click on a submenu header does not always open it.
# It keeps looking until the submenu opens, because on a busy PC the tab's menu can come late: in the full
# run of 2026-12-24 PowerPane was busy for 1.5 s, and one look 0.7 s after the right-click found no menu.
function Expand-MenuItem([string]$Name, [int]$TimeoutSec = 10) {
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $why = 'not found'
    do {
        foreach ($el in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            try {
                if ($el.Current.ControlType.ProgrammaticName -ne 'ControlType.MenuItem') { continue }
                $waited = $clock.Elapsed.TotalSeconds
                $el.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
                if ($waited -gt 2) { Note ("waited {0:N1} s more for the menu item: {1}" -f $waited, $Name) }
                Start-Sleep -Milliseconds 800
                return $true
            }
            catch { $why = "expand failed: $_" }   # The menu was still opening, or went away. Look again.
        }
        Start-Sleep -Milliseconds 300
    } while ($clock.Elapsed.TotalSeconds -lt $TimeoutSec)
    Note "menu item '$Name' did not open in $TimeoutSec s: $why"
    return $false
}
# Right-click a tab, open one of the two profile submenus, and choose a profile. Returns exactly one
# boolean: the screenshot's "saved" line goes to the host, because a second value in the output stream
# turned the result into an array that Check could not take, and the check then counted nothing.
function Send-Tab([string]$Tab, [string]$Submenu, [string]$ProfileName, [string]$Shot) {
    $el = Find-InPane $Tab 3
    if (-not $el) { Note "tab not found: $Tab"; return $false }
    Click-Element $el -Right; Start-Sleep -Milliseconds 700
    if (-not (Expand-MenuItem $Submenu)) { Note "submenu not found: $Submenu"; Close-AllMenus | Out-Host; return $false }
    Save-ExplorerWindow $Shot | Out-Host
    $ok = @(Click-MenuItem $ProfileName)
    Start-Sleep -Seconds 3
    return [bool]($ok[-1] -eq $true)
}

Stop-Pane
Build-World
Set-Profiles 0
Start-Pane -Shows 'Alpha'
Save-ExplorerWindow 'tab2prof-00-start'

'== 1. start =='
Check 'the group shows three tabs' ((Shown-Tabs) -eq 'Alpha | Bravo | Charlie') (Shown-Tabs)

'== 2. move Bravo to Labhome =='
Check 'choose Move to profile > Labhome on Bravo' (Send-Tab 'Bravo' 'Move to profile' 'Labhome' 'tab2prof-01-move-menu')
Check 'the pane no longer shows Bravo' ((Shown-Tabs) -eq 'Alpha | Charlie') (Shown-Tabs)
Check 'Bravo left the group on disk' ((Stored-Tabs $groupDir) -eq '01_Alpha | 03_Charlie') (Stored-Tabs $groupDir)
Check 'Labhome has Bravo as a group of one tab' ((Stored-Tabs "$homeRoot\01_Bravo") -eq '01_Bravo') (Stored-Tabs "$homeRoot\01_Bravo")
Check 'Bravo kept its pins in order' ((Stored-Pins "$homeRoot\01_Bravo\01_Bravo") -eq '001_Banana.lnk | 002_Blueberry.lnk') (Stored-Pins "$homeRoot\01_Bravo\01_Bravo")
Save-ExplorerWindow 'tab2prof-02-after-move'

'== 3. copy Charlie to Labhome =='
Check 'choose Copy to profile > Labhome on Charlie' (Send-Tab 'Charlie' 'Copy to profile' 'Labhome' 'tab2prof-03-copy-menu')
Check 'the pane still shows Charlie' ((Shown-Tabs) -eq 'Alpha | Charlie') (Shown-Tabs)
Check 'Charlie is still in the group on disk' ((Stored-Tabs $groupDir) -eq '01_Alpha | 03_Charlie') (Stored-Tabs $groupDir)
Check 'Labhome has a copy of Charlie' ((Stored-Pins "$homeRoot\02_Charlie\01_Charlie") -eq '001_Cherry.lnk') (Stored-Pins "$homeRoot\02_Charlie\01_Charlie")
Save-ExplorerWindow 'tab2prof-04-after-copy'

'== 4. Labhome shows both groups =='
Stop-Pane
Set-Profiles 1
Start-Pane -Shows 'Banana'
foreach ($pin in 'Banana', 'Blueberry', 'Cherry') {
    Check "Labhome shows the pin $pin" ((Count-PaneName $pin) -gt 0) ''
}
Check 'Labhome does not show Apple, which stayed behind' ((Count-PaneName 'Apple') -eq 0) ''
Save-ExplorerWindow 'tab2prof-05-labhome'

"RESULT: fails=$script:fails"
