# #300 Duplicate a profile: Sandbox checks on the feat/duplicate-profile-300 build.
# Host steps: start.ps1 -Exe <worktree exe>; start.ps1 stages lib\pane.ps1 for the job; then
#   pwsh -File tests\ui\sandbox\job.ps1 -Name dup300 -File tests\ui\jobs\duplicate-profile.ps1 -TimeoutSec 600
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
$settingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'
$profilesDir = Join-Path $env:APPDATA 'PowerPane\Profiles'
$workGroups = "$profilesDir\Work\Groups"
$t0 = [datetime]'2026-11-01 09:00'

function Set-Profiles {
    $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $list = @(
        [pscustomobject][ordered]@{ name = 'Work'; groupsPath = '%APPDATA%\PowerPane\Profiles\Work\Groups'; recentsMaxCount = 25; sidebarWidthPx = 300; hiddenFromRow = $true },
        [pscustomobject][ordered]@{ name = 'Home'; groupsPath = '%APPDATA%\PowerPane\Profiles\Home\Groups'; recentsMaxCount = 15; sidebarWidthPx = 220 }
    )
    foreach ($kv in @(@('profiles', $list), @('activeProfile', 1), @('groupsPath', '%APPDATA%\PowerPane\Profiles\Home\Groups'),
                      @('recentsMaxCount', 15), @('sidebarWidthPx', 220), @('showProfileTabs', $true), @('profileTabsAutoHide', $false))) {
        if ($s.PSObject.Properties[$kv[0]]) { $s.($kv[0]) = $kv[1] } else { $s | Add-Member -NotePropertyName $kv[0] -NotePropertyValue $kv[1] }
    }
    [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}
function Build-World {
    if (Test-Path $profilesDir) { Remove-Item $profilesDir -Recurse -Force }
    [void](New-PinAt "$workGroups\01_Projects\01_Apollo" 1 'Reports' $t0)
    [void](New-PinAt "$workGroups\01_Projects\01_Apollo" 2 'Plans' $t0.AddDays(1))
    [void](New-PinAt "$workGroups\01_Projects\02_Borealis" 1 'Drawings' $t0)
    [IO.File]::WriteAllText("$workGroups\01_Projects\02_Borealis\.pane-sort", 'recent')
    [void](New-PinAt "$workGroups\02_Reference\01_Reference" 1 'Contoso' $t0)
    New-Item -ItemType Directory -Force "$workGroups\03_Archive" | Out-Null
    New-Item -ItemType Directory -Force "$profilesDir\Home\Groups" | Out-Null
    # A folder a removed profile left behind, under the name the second copy will ask for.
    New-Item -ItemType Directory -Force "$profilesDir\Work copy 2\Groups\01_Leftover" | Out-Null
}
function Tree([string]$Root) {
    if (-not (Test-Path $Root)) { return '(missing)' }
    (@(Get-ChildItem $Root -Recurse -Force | ForEach-Object { $_.FullName.Substring($Root.Length) } | Sort-Object) -join ' ; ')
}
function Saved { Get-Content $settingsPath -Raw | ConvertFrom-Json }
function Value([string]$Name) {
    $el = Find-InPane $Name 4
    if (-not $el) { return '(missing)' }
    $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Set-Value([string]$Name, [string]$Text) {
    $el = Find-InPane $Name 4
    if ($el) { $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Text) }
}
function Invoke-Pane([string]$Name) {
    $el = Find-InPane $Name 5
    if (-not $el) { Note "not found: $Name"; return $false }
    try { $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { Click-Element $el }
    Start-Sleep -Milliseconds 800
    return $true
}
function Close-Settings {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
        $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
        foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $c)) {
            if ($w.Current.Name -like '*Settings*') { try { $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { } }
        }
    }
    Start-Sleep -Seconds 2
}

if (Get-Process PowerPane -ErrorAction SilentlyContinue) { Stop-Pane }
Build-World
Set-Profiles
$workBefore = Tree $workGroups
Start-Pane 10
Save-Screen 'd300-00-start'

'== 1. Duplicate opens a row with the name filled in =='
[void](Click-Name 'Settings'); Start-Sleep -Seconds 4
[void](Click-Name 'Groups & profiles'); Start-Sleep -Seconds 2
Check 'open the Work page' (Invoke-Pane 'Open profile Work')
Start-Sleep -Seconds 1
Check 'the header card has Duplicate profile Work' (Has-Pane 'Duplicate profile Work')
Check 'press Duplicate profile Work' (Invoke-Pane 'Duplicate profile Work')
$offered = Value 'Name for the copy of profile Work'
Check 'the name offered is Work copy' ($offered -eq 'Work copy') $offered
Save-Screen 'd300-01-duplicate-row'

'== 2. a name another profile has is refused =='
Set-Value 'Name for the copy of profile Work' 'home'
Check 'press Duplicate' (Invoke-Pane 'Duplicate')
Start-Sleep -Seconds 1
Check 'the refusal is shown' (Has-Pane 'A profile is already called "home". Choose another name.')
Check 'nothing was added' (@((Saved).profiles).Count -eq 2) ("profiles: " + @((Saved).profiles).Count)
Save-Screen 'd300-02-name-refused'

'== 3. the copy =='
Set-Value 'Name for the copy of profile Work' 'Work copy'
Check 'press Duplicate' (Invoke-Pane 'Duplicate')
Start-Sleep -Seconds 4
$s = Saved
$copy = @($s.profiles)[-1]
Check 'three profiles now' (@($s.profiles).Count -eq 3) ("profiles: " + @($s.profiles).Count)
Check 'the copy is last and named Work copy' ($copy.name -eq 'Work copy') $copy.name
Check 'the copy has its own folder' ($copy.groupsPath -eq '%APPDATA%\PowerPane\Profiles\Work copy\Groups') $copy.groupsPath
Check 'the copy has Work''s Recents count and width' (($copy.recentsMaxCount -eq 25) -and ($copy.sidebarWidthPx -eq 300)) ("$($copy.recentsMaxCount) / $($copy.sidebarWidthPx)")
Check 'the copy is shown in the profile row' (-not $copy.hiddenFromRow)
Check 'Home is still active' ($s.activeProfile -eq 1) ("activeProfile " + $s.activeProfile)
Check 'the copy holds every group, tab, pin and marker of Work' ((Tree "$profilesDir\Work copy\Groups") -eq $workBefore) (Tree "$profilesDir\Work copy\Groups")
Check 'the copied sort marker reads recent' ((Get-Marker "$profilesDir\Work copy\Groups\01_Projects\02_Borealis") -eq 'recent')
Check 'the page opened on Work copy' (Has-Pane 'Duplicate profile Work copy')
Save-Screen 'd300-03-copy-page'

'== 4. a second copy skips a folder left on disk =='
[void](Click-Name 'Groups & profiles'); Start-Sleep -Seconds 2
[void](Invoke-Pane 'Open profile Work'); Start-Sleep -Seconds 1
[void](Invoke-Pane 'Duplicate profile Work')
$offered = Value 'Name for the copy of profile Work'
Check 'the name offered is Work copy 2' ($offered -eq 'Work copy 2') $offered
Check 'press Duplicate' (Invoke-Pane 'Duplicate')
Start-Sleep -Seconds 4
$copy2 = @((Saved).profiles)[-1]
Check 'the second copy is named Work copy 2' ($copy2.name -eq 'Work copy 2') $copy2.name
Check 'and has a numbered folder past the leftover' ($copy2.groupsPath -eq '%APPDATA%\PowerPane\Profiles\Work copy 2 2\Groups') $copy2.groupsPath
Check 'the leftover folder is untouched' ((Tree "$profilesDir\Work copy 2\Groups") -eq '\01_Leftover') (Tree "$profilesDir\Work copy 2\Groups")
Check 'Work''s own folder is unchanged' ((Tree $workGroups) -eq $workBefore)

'== 5. the Backup page says groups are not in an exported file =='
[void](Click-Name 'Backup & restore'); Start-Sleep -Seconds 2
# The card's text changed with snapshots (#402), which do hold them.
Check 'the file card says it holds no groups and pins' (Has-Pane 'Save every setting to one file, or replace them all from one, such as on another PC. The file does not hold your groups and pins. It does hold the passwords of remote drives, as plain text.')
Save-Screen 'd300-04-backup-page'

'== 6. the pane: Home stays active, the copies get chips, Work stays hidden =='
Close-Settings
Check 'a Work copy chip' ((Count-PaneName 'Work copy') -gt 0)
Check 'a Work copy 2 chip' ((Count-PaneName 'Work copy 2') -gt 0)
Check 'no Work chip, since Work is hidden and not active' ((Count-PaneName 'Work') -eq 0)
Save-ExplorerWindow 'd300-05-pane-chips'

"RESULT: fails=$script:fails"
