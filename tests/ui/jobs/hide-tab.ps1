# Suite job: hiding a tab and showing it again (#420). Hide tab in the tab's menu takes the tab out of the
# row and keeps its folder and pins, the tab beside it becomes the selected one, a move steps over a
# hidden tab, and a restart keeps all of it. Settings lists every tab with a switch, shows a hidden tab
# again, and can hide a group's only tab, which takes the group out of the pane.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name hidetab -File tests\ui\jobs\hide-tab.ps1 -TimeoutSec 400
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

$t0 = [datetime]'2026-11-01 09:00'
$labels = 'Alpha', 'Bravo', 'Charlie'
$tabDir = "$script:GroupsDir\01_Tablab"

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    [void](New-PinAt "$tabDir\01_Alpha" 1 'Banana' $t0)
    [void](New-PinAt "$tabDir\02_Bravo" 1 'Cherry' $t0)
    [void](New-PinAt "$tabDir\03_Charlie" 1 'Mango' $t0)
    [void](New-PinAt "$script:GroupsDir\02_Solo\01_Solo" 1 'Papaya' $t0)
}
function Stored-Tabs { Join-Order @(Get-ChildItem $tabDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.Name }) }
function Hidden-Tabs { Join-Order @(Get-ChildItem $script:GroupsDir -Recurse -File -Force -Filter '.pane-hidden' | Sort-Object FullName | ForEach-Object { $_.Directory.Name }) }
# The tabs of the first group as the pane shows them, left to right.
function Shown-Tabs { Join-Order @(Get-PaneTexts | Where-Object { $labels -contains $_.Name -and $_.Y -ge 0 } | Sort-Object X | ForEach-Object { $_.Name } | Select-Object -Unique) }
function Wait-Until([scriptblock]$Test, [int]$TimeoutSec = 10) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while (-not (& $Test) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    Start-Sleep -Milliseconds 1500   # the pane rebuilds after the disk work
}
function Find-MenuItem([string]$Entry) {
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Entry
    foreach ($item in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
        if ($item.Current.ControlType.ProgrammaticName -eq 'ControlType.MenuItem') { return $item }
    }
}
# Right-click a tab or header and wait until its menu has $Entry. On a busy PC the menu can come late.
function Open-Menu([string]$On, [string]$Entry, [int]$TimeoutSec = 10) {
    $el = Find-InPane $On 5
    if (-not $el) { Note "not found in the pane: $On"; return $null }
    Click-Element $el -Right
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        Start-Sleep -Milliseconds 500
        $item = Find-MenuItem $Entry
        if ($item) { return $item }
    } while ((Get-Date) -lt $deadline)
    Note "menu item not found: $Entry"
    return $null
}
function Choose([string]$On, [string]$Entry, [string]$Shot) {
    $item = Open-Menu $On $Entry
    if (-not $item) { Close-AllMenus | Out-Host; return $false }
    if ($Shot) { Save-ExplorerWindow $Shot | Out-Host }
    Click-Element $item
    return $true
}
function Switch-Tab([string]$Name) {
    $el = Find-InPane $Name 5
    if (-not $el) { Note "switch not found: $Name"; return $false }
    try { $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); return $true }
    catch { Note "toggle failed: $_"; return $false }
}
function Close-Settings {
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $c)) {
            if ($w.Current.Name -like '*Settings*') { try { $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { } }
        }
    }
    Start-Sleep -Seconds 2
}

Stop-Pane
Build-World
Start-Pane -Shows 'Alpha'

'== 1. hide the selected tab =='
Check 'select Bravo' (Click-Pane 'Bravo') ''
Start-Sleep -Seconds 1
Check 'Bravo is selected' (Has-Pane 'Cherry') ''
Check 'choose Hide tab on Bravo' (Choose 'Bravo' 'Hide tab' 'hidetab-01-menu') ''
Wait-Until { (Hidden-Tabs) -eq '02_Bravo' }
Check 'only Bravo has the marker' ((Hidden-Tabs) -eq '02_Bravo') (Hidden-Tabs)
Check 'the row shows Alpha and Charlie' ((Shown-Tabs) -eq 'Alpha | Charlie') (Shown-Tabs)
Check 'Charlie is the selected tab now' ((Has-Pane 'Mango') -and (Count-PaneName 'Cherry') -eq 0) ''
Check 'the folder and its pin are still there' (Test-Path "$tabDir\02_Bravo\001_Cherry.lnk") ''
Save-ExplorerWindow 'hidetab-02-hidden'

'== 2. a move steps over the hidden tab =='
Check 'choose Move tab right on Alpha' (Choose 'Alpha' 'Move tab right' '') ''
Wait-Until { (Stored-Tabs) -eq '01_Bravo | 02_Charlie | 03_Alpha' }
Check 'the row shows Charlie, then Alpha' ((Shown-Tabs) -eq 'Charlie | Alpha') (Shown-Tabs)
Check 'Bravo is still the hidden one' ((Hidden-Tabs) -eq '01_Bravo') (Hidden-Tabs)

'== 3. one tab left shows as a plain header =='
Check 'choose Hide tab on Charlie' (Choose 'Charlie' 'Hide tab' '') ''
Wait-Until { (Hidden-Tabs) -eq '01_Bravo | 02_Charlie' }
Check 'only Alpha shows, with its pin' ((Shown-Tabs) -eq 'Alpha' -and (Has-Pane 'Banana')) (Shown-Tabs)
Check 'the header menu opens' ([bool](Open-Menu 'Alpha' 'Duplicate group')) ''
Check 'the header menu has no Hide tab' (-not (Find-MenuItem 'Hide tab')) ''
Save-ExplorerWindow 'hidetab-03-header-menu'
Close-AllMenus

'== 4. a restart keeps it =='
Stop-Pane
Start-Pane -Shows 'Alpha'
Check 'only Alpha shows after a restart' ((Shown-Tabs) -eq 'Alpha') (Shown-Tabs)

'== 5. Settings shows a hidden tab again =='
$profileName = @((Get-Content (Join-Path $env:APPDATA 'PowerPane\settings.json') -Raw | ConvertFrom-Json).profiles)[0].name
[void](Click-Name 'Settings'); Start-Sleep -Seconds 4
[void](Click-Name 'Groups & profiles'); Start-Sleep -Seconds 2
$card = Find-InPane "Open profile $profileName" 5
if ($card) { Click-Element $card; Start-Sleep -Seconds 2 }
Check 'the profile page opens' ([bool]$card) ''
$group = 'Bravo / Charlie / Alpha'
Check 'the switch of Bravo reads Off' ((Get-ToggleState "Show tab Bravo of $group") -eq 'Off') (Get-ToggleState "Show tab Bravo of $group")
Check 'the switch of Alpha reads On' ((Get-ToggleState "Show tab Alpha of $group") -eq 'On') (Get-ToggleState "Show tab Alpha of $group")
Save-Screen 'hidetab-04-settings'
Check 'turn Bravo on' (Switch-Tab "Show tab Bravo of $group") ''
Wait-Until { (Hidden-Tabs) -eq '02_Charlie' }
Check 'Bravo has no marker any more' ((Hidden-Tabs) -eq '02_Charlie') (Hidden-Tabs)

'== 6. a group with every tab hidden is not drawn =='
$tabs = Find-InPane 'Show or hide the tabs of Solo' 5
if ($tabs) { try { $tabs.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { Note "invoke failed: $_" } }
Start-Sleep -Seconds 1
Check 'turn Solo off' (Switch-Tab 'Show tab Solo of Solo') ''
Wait-Until { (Hidden-Tabs) -eq '02_Charlie | 01_Solo' }
Check 'the pane shows no pin of Solo' ((Count-PaneName 'Papaya') -eq 0) ''
Save-Screen 'hidetab-05-group-hidden'
Check 'turn Solo on again' (Switch-Tab 'Show tab Solo of Solo') ''
Wait-Until { (Hidden-Tabs) -eq '02_Charlie' }
Check 'the pane shows Solo again' (Has-Pane 'Papaya') ''
Close-Settings
Check 'the row shows Bravo and Alpha' ((Shown-Tabs) -eq 'Bravo | Alpha') (Shown-Tabs)
Check 'Bravo still opens its pin' ((Click-Pane 'Bravo') -and (Has-Pane 'Cherry')) ''
Save-ExplorerWindow 'hidetab-06-shown-again'

"RESULT: fails=$script:fails"
