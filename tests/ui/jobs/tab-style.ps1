# Suite job: a tab's icon and icon colour (#369). The Icon and Icon colour submenus on the tab menu and on a
# single-tab group's header menu write a .pane-style marker in the tab's folder, the colour submenu stays
# disabled until there is an icon, the style follows the folder through a move and a restart, choosing no
# icon deletes the marker, and the tab is one UI Automation tab item named after the tab with no glyph
# read aloud. The icon is hidden from UI Automation, so the job reads the marker on disk and keeps
# screenshots for a look. A contrast theme is covered by unit tests, not here.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name tabstyle -File tests\ui\jobs\tab-style.ps1 -TimeoutSec 400
# pane.ps1 is loaded before suite-lib.ps1, so Check and Write-Result are the suite library's.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1
Add-Type -AssemblyName System.Windows.Forms

$tabs = 'Apollo', 'Borealis', 'Docs'
$pins = 'Atlas', 'Beacon', 'Dossier'
$projects = "$script:GroupsDir\01_Projects"
$clients = "$script:GroupsDir\02_Clients\01_Clients"
$t0 = [datetime]'2026-11-01 09:00'

function Build-World {
    if (Test-Path $script:GroupsDir) { Remove-Item $script:GroupsDir -Recurse -Force }
    for ($i = 0; $i -lt 3; $i++) {
        [void](New-PinAt ("$projects\0{0}_{1}" -f ($i + 1), $tabs[$i]) 1 $pins[$i] $t0)
    }
    [void](New-PinAt $clients 1 'Contract' $t0)
}

# The marker's text in one tab folder found by its name, lower case, lines joined by "|", or '' when absent.
function Marker-Of([string]$GroupDir, [string]$TabName) {
    $dir = Get-ChildItem $GroupDir -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match ('^\d+_' + [regex]::Escape($TabName) + '$') } | Select-Object -First 1
    if (-not $dir) { return '(no folder)' }
    $f = Join-Path $dir.FullName '.pane-style'
    if (-not (Test-Path $f)) { return '' }
    ((Get-Content $f | Where-Object { $_.Trim() }) -join '|').ToLowerInvariant()
}
function Markers-Anywhere { @(Get-ChildItem $script:GroupsDir -Recurse -Force -Filter '.pane-style' -ErrorAction SilentlyContinue).Count }
function Stray-Temps { @(Get-ChildItem $script:GroupsDir -Recurse -Force -Filter '.pane-style.*.tmp' -ErrorAction SilentlyContinue).Count }

function Open-TabMenu([string]$Name) {
    Close-AllMenus
    $ok = Click-Pane $Name -Right
    Start-Sleep -Milliseconds 800
    return $ok
}
# Opens a submenu by its name and chooses one entry in it.
function Choose([string]$Submenu, [string]$Entry) {
    if (-not (Invoke-ClickName $Submenu)) { return $false }
    Start-Sleep -Milliseconds 700
    if (-not (Find-Element $Entry 2)) { Note "no entry '$Entry' under '$Submenu'"; Close-AllMenus; return $false }
    [void](Invoke-ClickName $Entry)
    Start-Sleep -Milliseconds 1500
    return $true
}
function Enabled([string]$Name) {
    $el = Find-Element $Name 2
    if (-not $el) { return $null }
    return [bool]$el.Current.IsEnabled
}

Stop-Pane
Build-World
Start-Pane -Shows 'Borealis'
Save-ExplorerWindow 'tabstyle-00-start'

'== 1. nothing is styled until someone chooses =='
Check 'no marker anywhere' ((Markers-Anywhere) -eq 0)
$b = Find-InPane 'Borealis' 3
Check 'Borealis is a tab item named after the tab' ($b -and $b.Current.ControlType.ProgrammaticName -eq 'ControlType.TabItem') $(if ($b) { $b.Current.ControlType.ProgrammaticName })
$a = Find-InPane 'Apollo' 3
Check 'the selected tab says Selected' ($a -and $a.Current.ItemStatus -eq 'Selected') $(if ($a) { $a.Current.ItemStatus })
Check 'an unselected tab does not' ($b -and $b.Current.ItemStatus -ne 'Selected')

'== 2. the colour submenu waits for an icon =='
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
Check '  the menu has Icon' ([bool](Find-Element 'Icon' 2))
Check '  Icon colour says to choose an icon first, and is disabled' ((Enabled 'Icon colour (choose an icon first)') -eq $false)
Close-AllMenus

'== 3. choose an icon, then a colour =='
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
Check '  Icon > Cloud' (Choose 'Icon' 'Cloud')
Check '  the marker says icon=cloud' ((Marker-Of $projects 'Borealis') -eq 'icon=cloud') (Marker-Of $projects 'Borealis')
Check '  the other tabs have no marker' ((Markers-Anywhere) -eq 1)
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
Check '  Icon colour is enabled now' ((Enabled 'Icon colour') -eq $true)
Check '  Icon colour > Teal' (Choose 'Icon colour' 'Teal')
Check '  the marker keeps the icon and adds the colour' ((Marker-Of $projects 'Borealis') -match '^(icon=cloud\|color=teal|color=teal\|icon=cloud)$') (Marker-Of $projects 'Borealis')
Check '  no temporary file is left' ((Stray-Temps) -eq 0)
$glyphText = @(Get-PaneTexts | Where-Object { $_.Name -eq [string][char]0xE753 })
Check '  the glyph is not read out as text' ($glyphText.Count -eq 0)
Check '  Borealis is still found by its name' ([bool](Find-InPane 'Borealis' 2))
Save-ExplorerWindow 'tabstyle-01-cloud-teal'

'== 4. the submenu shows the current choice =='
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
[void](Invoke-ClickName 'Icon'); Start-Sleep -Milliseconds 700
$cloud = Find-Element 'Cloud' 2
$state = $null
if ($cloud) { try { $state = $cloud.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState } catch { } }
Check '  Cloud is checked' ("$state" -eq 'On') "$state"
Close-AllMenus

'== 5. a single-tab group: the header menu =='
Check 'right-click CLIENTS' (Open-TabMenu 'CLIENTS')
Check '  Icon > Star' (Choose 'Icon' 'Star')
Check '  the marker sits in the tab folder' ((Marker-Of "$script:GroupsDir\02_Clients" 'Clients') -eq 'icon=star') (Marker-Of "$script:GroupsDir\02_Clients" 'Clients')
Check '  Contract is still shown' ([bool](Find-InPane 'Contract' 2))
Save-ExplorerWindow 'tabstyle-02-star'

'== 6. the style follows the folder through a move and a restart =='
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
if (Find-Element 'Move tab right' 2) { [void](Invoke-ClickName 'Move tab right'); Start-Sleep -Milliseconds 1500 }
$order = (@(Get-ChildItem $projects -Directory | Sort-Object Name | ForEach-Object { $_.Name -replace '^\d+_', '' }) -join ' | ')
Check '  Borealis moved right' ($order -eq 'Apollo | Docs | Borealis') $order
Check '  its marker moved with it' ((Marker-Of $projects 'Borealis') -match 'icon=cloud') (Marker-Of $projects 'Borealis')
Stop-Pane
Start-Pane -Shows 'Borealis'
Check 'after a restart, Icon colour is enabled for Borealis' ((Open-TabMenu 'Borealis') -and ((Enabled 'Icon colour') -eq $true))
Close-AllMenus

'== 7. no icon clears the colour and deletes the marker =='
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
Check '  Icon > None' (Choose 'Icon' 'None')
Check '  the marker is gone' ((Marker-Of $projects 'Borealis') -eq '') (Marker-Of $projects 'Borealis')
Check 'right-click Borealis' (Open-TabMenu 'Borealis')
Check '  Icon colour is disabled again' ((Enabled 'Icon colour (choose an icon first)') -eq $false)
Close-AllMenus
Check 'only the Clients marker is left' ((Markers-Anywhere) -eq 1)
Check 'no temporary file is left' ((Stray-Temps) -eq 0)
Check 'the pins are all still there' ((@(Get-ChildItem $script:GroupsDir -Recurse -Filter '*.lnk').Count) -eq 4)

Save-ExplorerWindow 'tabstyle-03-end'
Write-Result
