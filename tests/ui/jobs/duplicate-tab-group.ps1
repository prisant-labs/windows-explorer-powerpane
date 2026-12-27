# Suite job: Duplicate tab and Duplicate group from their right-click menus (#419). Each copy lands right
# after its original, with its pins in order and its sort and style markers. A second copy is numbered,
# and a restart keeps the order. A collapsed group below a duplicated one stays collapsed (#423).
#   pwsh -File tests\ui\sandbox\job.ps1 -Name duptab -File tests\ui\jobs\duplicate-tab-group.ps1 -TimeoutSec 300
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1

$t0 = [datetime]'2026-11-01 09:00'
$labels = 'Alpha', 'Alpha copy', 'Alpha copy 2', 'Bravo', 'Solo', 'Solo copy', 'Last'

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    [void](New-PinAt "$script:GroupsDir\01_Tablab\01_Alpha" 1 'Banana' $t0)
    [void](New-PinAt "$script:GroupsDir\01_Tablab\01_Alpha" 2 'Apple' $t0.AddHours(1))
    [IO.File]::WriteAllText("$script:GroupsDir\01_Tablab\01_Alpha\.pane-sort", 'name')
    [IO.File]::WriteAllText("$script:GroupsDir\01_Tablab\01_Alpha\.pane-style", "icon=folder`r`ncolor=blue`r`n")
    [void](New-PinAt "$script:GroupsDir\01_Tablab\02_Bravo" 1 'Cherry' $t0)
    [void](New-PinAt "$script:GroupsDir\02_Solo\01_Solo" 1 'Mango' $t0)
    [void](New-PinAt "$script:GroupsDir\03_Last\01_Last" 1 'Papaya' $t0)
}
function Stored-Folders([string]$Dir) { Join-Order @(Get-ChildItem $Dir -Directory -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.Name }) }
function Stored-Files([string]$Dir) { Join-Order @(Get-ChildItem $Dir -File -Force -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $_.Name }) }
# The labels on one row of the pane, left to right: the row that shows $Anchor.
function Shown-Row([string]$Anchor) {
    $all = @(Get-PaneTexts | Where-Object { $labels -contains $_.Name -and $_.Y -ge 0 })
    $at = @($all | Where-Object { $_.Name -eq $Anchor })[0]
    if (-not $at) { return '' }
    Join-Order @($all | Where-Object { [math]::Abs($_.Y - $at.Y) -le 8 } | Sort-Object X | ForEach-Object { $_.Name } | Select-Object -Unique)
}
function Shown-Headers { Join-Order @(Get-RowOrder @('Solo', 'Solo copy', 'Last')) }
function Wait-Stored([string]$Dir, [string]$Want, [int]$TimeoutSec = 10) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Stored-Folders $Dir) -ne $Want -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    Start-Sleep -Milliseconds 1500   # the pane rebuilds after the disk work
}
# Right-click a tab or header, wait for its menu, and choose an entry. Only a menu item counts, and it
# keeps looking, because on a busy PC the menu can come late.
function Choose([string]$On, [string]$Entry, [string]$Shot, [int]$TimeoutSec = 10) {
    $el = Find-InPane $On 5
    if (-not $el) { Note "not found in the pane: $On"; return $false }
    Click-Element $el -Right
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Entry
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        Start-Sleep -Milliseconds 500
        foreach ($item in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
            if ($item.Current.ControlType.ProgrammaticName -ne 'ControlType.MenuItem') { continue }
            Save-ExplorerWindow $Shot | Out-Host
            Click-Element $item
            return $true
        }
    } while ((Get-Date) -lt $deadline)
    Note "menu item not found: $Entry"
    Close-AllMenus | Out-Host
    return $false
}

Stop-Pane
Build-World
Start-Pane -Shows 'Alpha'
Save-ExplorerWindow 'duptab-00-start'
$tabDir = "$script:GroupsDir\01_Tablab"

'== 1. duplicate a tab =='
Check 'select Bravo' (Click-Pane 'Bravo') ''
Start-Sleep -Seconds 1
Check 'choose Duplicate tab on Alpha' (Choose 'Alpha' 'Duplicate tab' 'duptab-01-tab-menu') ''
$want = '01_Alpha | 02_Alpha copy | 03_Bravo'
Wait-Stored $tabDir $want
Check 'the copy is right after Alpha on disk' ((Stored-Folders $tabDir) -eq $want) (Stored-Folders $tabDir)
Check 'the pane shows the copy right after Alpha' ((Shown-Row 'Alpha') -eq 'Alpha | Alpha copy | Bravo') (Shown-Row 'Alpha')
Check 'the copy has the pins and both markers' ((Stored-Files "$tabDir\02_Alpha copy") -eq (Stored-Files "$tabDir\01_Alpha")) (Stored-Files "$tabDir\02_Alpha copy")
Check 'the copy keeps the sort mode' ((Get-Marker "$tabDir\02_Alpha copy") -eq 'name') (Get-Marker "$tabDir\02_Alpha copy")
Check 'Bravo is still the selected tab' ((Has-Pane 'Cherry') -and (Count-PaneName 'Banana') -eq 0) ''
Save-ExplorerWindow 'duptab-02-after-tab'

'== 2. a second copy is numbered =='
Check 'choose Duplicate tab on Alpha again' (Choose 'Alpha' 'Duplicate tab' 'duptab-03-tab-menu') ''
$want = '01_Alpha | 02_Alpha copy 2 | 03_Alpha copy | 04_Bravo'
Wait-Stored $tabDir $want
Check 'the second copy is named copy 2, right after Alpha' ((Stored-Folders $tabDir) -eq $want) (Stored-Folders $tabDir)

'== 3. duplicate a group with one tab =='
Check 'collapse Last' (Click-Pane 'Last') ''
Start-Sleep -Seconds 1
Check 'Last is collapsed' (-not (Has-Pane 'Papaya' 1)) ''
Check 'choose Duplicate group on Solo' (Choose 'Solo' 'Duplicate group' 'duptab-04-group-menu') ''
$want = '01_Tablab | 02_Solo | 03_Solo copy | 04_Last'
Wait-Stored $script:GroupsDir $want
Check 'the copy is right after Solo on disk' ((Stored-Folders $script:GroupsDir) -eq $want) (Stored-Folders $script:GroupsDir)
Check 'the pane shows Solo copy between Solo and Last' ((Shown-Headers) -eq 'Solo | Solo copy | Last') (Shown-Headers)
Check 'the copy has the pin' ((Stored-Files "$script:GroupsDir\03_Solo copy\01_Solo copy") -eq '001_Mango.lnk') (Stored-Files "$script:GroupsDir\03_Solo copy\01_Solo copy")
Check 'Last is still collapsed with its new number' (-not (Has-Pane 'Papaya' 2)) ''
Save-ExplorerWindow 'duptab-05-after-group'

'== 4. a restart keeps the order =='
Stop-Pane
Start-Pane -Shows 'Solo copy'
Check 'Solo copy is still between Solo and Last' ((Shown-Headers) -eq 'Solo | Solo copy | Last') (Shown-Headers)
Check 'Last is still collapsed after a restart' (-not (Has-Pane 'Papaya' 2)) ''
Check 'the tab copies are still on disk' ((Stored-Folders $tabDir) -eq '01_Alpha | 02_Alpha copy 2 | 03_Alpha copy | 04_Bravo') (Stored-Folders $tabDir)
Save-ExplorerWindow 'duptab-06-after-restart'

"RESULT: fails=$script:fails"
