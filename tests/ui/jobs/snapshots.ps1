# Suite job for #402 (snapshots of settings, groups and pins). Two profiles, Work and Home. It takes a
# snapshot in Settings, deletes a group and changes a pin on disk, restores, and checks the folders, the
# settings file and the open pane. Then it checks what must stop a restore, the snapshot that a new
# version takes at its first start, and Delete.
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1
$data = Join-Path $env:APPDATA 'PowerPane'
$settingsPath = "$data\settings.json"
$snapshots = "$data\Snapshots"
$work = "$data\Profiles\Work\Groups"
$home2 = "$data\Profiles\Home\Groups"
$t0 = [datetime]'2026-11-01 09:00'

function Build-World {
    foreach ($d in "$data\Profiles", $snapshots) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
    [void](New-PinAt "$work\01_Projects\01_Apollo" 1 'Reports' $t0)
    [void](New-PinAt "$work\01_Projects\02_Borealis" 1 'Drawings' $t0)
    [IO.File]::WriteAllText("$work\01_Projects\02_Borealis\.pane-sort", 'recent')
    [void](New-PinAt "$work\02_Reference\01_Reference" 1 'Contoso' $t0)
    [void](New-PinAt "$home2\01_House\01_House" 1 'Garden' $t0)
    $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $list = @(
        [pscustomobject][ordered]@{ name = 'Work'; groupsPath = '%APPDATA%\PowerPane\Profiles\Work\Groups'; recentsMaxCount = 25; sidebarWidthPx = 260 },
        [pscustomobject][ordered]@{ name = 'Home'; groupsPath = '%APPDATA%\PowerPane\Profiles\Home\Groups'; recentsMaxCount = 15; sidebarWidthPx = 220 }
    )
    foreach ($kv in @(@('profiles', $list), @('activeProfile', 0), @('groupsPath', '%APPDATA%\PowerPane\Profiles\Work\Groups'), @('recentsMaxCount', 25), @('sidebarWidthPx', 260))) {
        if ($s.PSObject.Properties[$kv[0]]) { $s.($kv[0]) = $kv[1] } else { $s | Add-Member -NotePropertyName $kv[0] -NotePropertyValue $kv[1] }
    }
    [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}
function Tree([string]$Root) {
    if (-not (Test-Path $Root)) { return '(missing)' }
    (@(Get-ChildItem $Root -Recurse -Force | ForEach-Object { $_.FullName.Substring($Root.Length) } | Sort-Object) -join ' ; ')
}
function Saved { Get-Content $settingsPath -Raw | ConvertFrom-Json }
function Get-Snapshots {
    @(Get-ChildItem $snapshots -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '~*' } | Sort-Object Name | ForEach-Object {
        $m = Get-Content "$($_.FullName)\snapshot.json" -Raw | ConvertFrom-Json
        [pscustomobject]@{ Folder = $_.FullName; Name = $m.name; Reason = $m.reason }
    })
}
# A row's buttons carry the row's date, so they are found by how their name starts.
function Find-Starts([string]$Prefix, [int]$TimeoutSec = 6) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
            $c = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::Button)),
                (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id))
            foreach ($el in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
                if ($el.Current.Name.StartsWith($Prefix)) { return $el }
            }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}
function Press($el) {
    if (-not $el) { return $false }
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 800
    return $true
}
# A message's accessible name is its title and its text together, which is what a screen reader says.
function Press-Name([string]$Name) { Press (Find-InPane $Name 6) }
function Wait-Until([scriptblock]$Test, [int]$Sec = 20) {
    $deadline = (Get-Date).AddSeconds($Sec)
    do { if (& $Test) { return $true }; Start-Sleep -Milliseconds 300 } while ((Get-Date) -lt $deadline)
    return $false
}
function Open-Backup {
    [void](Click-Name 'Settings'); [void](Find-InPane 'Backup & restore' 20)
    [void](Click-Name 'Backup & restore')
    [bool](Find-InPane 'Take a snapshot' 10)
}
# The first pane after a start can be slow on a busy PC, so it is waited for and never assumed.
function Start-Ready([string]$Shows) { Start-Pane; $ok = [bool](Find-InPane $Shows 40); Start-Sleep -Milliseconds 1500; $ok }

if (Get-Process PowerPane -ErrorAction SilentlyContinue) { Stop-Pane }
Build-World
$workBefore = Tree $work; $homeBefore = Tree $home2

'== 1. the first start of this version keeps a copy =='
Check 'the pane shows the Reference group' (Start-Ready 'Reference')
Check 'one snapshot was taken by itself' (Wait-Until { @(Get-Snapshots).Count -eq 1 })
Check 'its reason is the new version' (@(Get-Snapshots)[0].Reason -eq 'before-update')
Check 'it holds both profiles'' groups' ((Tree "$(@(Get-Snapshots)[0].Folder)\g0") -eq $workBefore -and (Tree "$(@(Get-Snapshots)[0].Folder)\g1") -eq $homeBefore)

'== 2. take one in Settings =='
Check 'the page shows Take a snapshot' (Open-Backup)
$box = Find-InPane 'Name for the snapshot, optional' 5
if ($box) { $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Before tidying') }
Check 'press Take a snapshot' (Press-Name 'Take a snapshot')
Check 'the page says what it holds' (Has-Pane 'Snapshot taken. 2 profiles, 3 groups, 4 pins.' 10)
Check 'the list has a row for it' ([bool](Find-Starts 'Restore Before tidying, '))
Check 'and one for the first start' ([bool](Find-Starts 'Restore Before version '))
Save-Screen 's402-01-list'

'== 3. restore after a group is gone and a profile was renamed =='
Stop-Pane
$s = Saved
$s.profiles[1].name = 'Cabin'
[IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
Check 'the pane is back with the renamed profile' (Start-Ready 'Reference')
Check 'the page opens again' (Open-Backup)
Check 'the settings name the other profile' ((@((Saved).profiles | ForEach-Object { $_.name }) -join ',') -eq 'Work,Cabin')
Remove-Item "$work\01_Projects" -Recurse -Force
[void](New-PinAt "$work\05_Mistake\01_Mistake" 1 'Oops' $t0)
Remove-Item "$home2\01_House" -Recurse -Force
Check 'the pane shows the damage' (Has-Pane 'Mistake' 15)
$changed = Tree $work
Check 'press Restore on the row' (Press (Find-Starts 'Restore Before tidying, '))
$first = Find-InPane 'Save a snapshot of my current setup first' 5
Check 'the save-first box is ticked' ([bool]($first -and $first.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On'))
Save-Screen 's402-02-question'
Check 'nothing changed yet' ((Tree $work) -eq $changed)
Check 'press Restore' (Press-Name 'Restore')
Check 'the page says it is done' (Has-Pane 'Snapshot restored. Your earlier setup is in the list as "Before a restore".' 20)
Check 'Work''s groups are back, with the sort marker' ((Tree $work) -eq $workBefore) (Tree $work)
Check 'Home''s groups are back too' ((Tree $home2) -eq $homeBefore) (Tree $home2)
Check 'no working folder is left beside them' (@(Get-ChildItem "$data\Profiles" -Recurse -Directory | Where-Object { $_.Name -like '*.~*' }).Count -eq 0)
Check 'the changed setup was saved first' ((Tree "$(@(Get-Snapshots | Where-Object { $_.Reason -eq 'before-restore' })[-1].Folder)\g0") -eq $changed)
Check 'the settings name the profile as before' (Wait-Until { (@((Saved).profiles | ForEach-Object { $_.name }) -join ',') -eq 'Work,Home' } 10)
Save-Screen 's402-03-restored'

'== 3b. restore with the box cleared =='
Remove-Item "$work\02_Reference" -Recurse -Force
$count = @(Get-Snapshots).Count; $bin = Get-RecycleCount
Check 'press Restore on the row once more' (Press (Find-Starts 'Restore Before tidying, '))
$first = Find-InPane 'Save a snapshot of my current setup first' 5
if ($first) { $first.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
Check 'press Restore with the box cleared' (Press-Name 'Restore')
Check 'the groups are back again' (Wait-Until { (Tree $work) -eq $workBefore }) (Tree $work)
Check 'the page says where the old groups went' (Has-Pane 'Snapshot restored. The groups that were replaced went to the Recycle Bin, if their drive has one.' 10)
Check 'and they are in it' ((Get-RecycleCount) -gt $bin) "$bin, then $(Get-RecycleCount)"
Check 'no snapshot was added this time' (@(Get-Snapshots).Count -eq $count)

'== 3c. export to a file, and import it with a change =='
$file = 'C:\Demo\s402-settings.json'
Remove-Item $file -Force -ErrorAction SilentlyContinue
Check 'press Export' (Press-Name 'Export settings to a file')
Check 'a dialog opens' (Wait-Until { [bool](Get-DialogTitle) } 15)
Start-Sleep -Seconds 2
Send-DialogKeys "$file{ENTER}"
Check 'the file is there' (Wait-Until { Test-Path $file } 15)
$s = Get-Content $file -Raw | ConvertFrom-Json
$s.profiles[1].name = 'Cottage'
[IO.File]::WriteAllText($file, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $true))
Check 'press Import' (Press-Name 'Import settings from a file')
Check 'a dialog opens for it' (Wait-Until { [bool](Get-DialogTitle) } 15)
Start-Sleep -Seconds 2
Send-DialogKeys "$file{ENTER}"
Check 'the page says it was imported' (Has-Pane 'Settings imported' 20)
Check 'the settings are the file''s' (Wait-Until { (@((Saved).profiles | ForEach-Object { $_.name }) -join ',') -eq 'Work,Cottage' } 10)
Check 'the pane shows the imported profile' (Has-Pane 'Cottage' 10)
Check 'the setup before it was saved first' (@(Get-Snapshots | Where-Object { $_.Reason -eq 'before-import' }).Count -eq 1)
Check 'the groups were left alone' ((Tree $work) -eq $workBefore)
$take = Find-InPane 'Take a snapshot' 5
Check 'the page can be used again' ([bool]($take -and $take.Current.IsEnabled))
Save-Screen 's402-06-imported'

'== 4. a file that is not PowerPane''s stops a restore =='
[IO.File]::WriteAllText("$work\02_Reference\notes.txt", 'invented')
$before = Tree $work; $count = @(Get-Snapshots).Count
Check 'press Restore on the row again' (Press (Find-Starts 'Restore Before tidying, '))
Check 'press Restore again' (Press-Name 'Restore')
$bar = Wait-Until { [bool](Find-InPane 'The snapshot was not restored' 1) } 15
Check 'the page says it was not restored' $bar
Check 'the groups are untouched' ((Tree $work) -eq $before)
Check 'and no snapshot was added' (@(Get-Snapshots).Count -eq $count)
Save-Screen 's402-04-refused'
Remove-Item "$work\02_Reference\notes.txt" -Force

'== 5. delete one =='
Check 'press Delete on the row' (Press (Find-Starts 'Delete Before tidying, '))
Check 'press Delete' (Press-Name 'Delete')
Check 'the snapshot is gone from disk' (Wait-Until { @(Get-Snapshots | Where-Object { $_.Name -eq 'Before tidying' }).Count -eq 0 })
Check 'and from the list' (Wait-Until { -not (Find-Starts 'Restore Before tidying, ' 1) })

'== 6. the pane and a second start =='
Check 'the open pane shows the restored tab' (Has-Pane 'Borealis' 10)
Save-ExplorerWindow 's402-05-pane'
$count = @(Get-Snapshots).Count
Stop-Pane
Check 'the pane is back after a restart' (Start-Ready 'Borealis')
Start-Sleep -Seconds 2
Check 'the same version takes no second snapshot' (@(Get-Snapshots).Count -eq $count)

Write-Result
