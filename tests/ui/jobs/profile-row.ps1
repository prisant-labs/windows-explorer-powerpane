# Sandbox check for #6: a profile hidden from the profile row gets no chip, unless it is active; the
# row disappears when only one chip would show; the Settings switch flips a chip live.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name prow -File tests\ui\jobs\profile-row.ps1 -TimeoutSec 400
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
$settingsPath = Join-Path $env:APPDATA 'PowerPane\settings.json'
$names = 'Alphaprof', 'Betaprof', 'Gammaprof'

function Set-Profiles([bool[]]$Hidden, [int]$Active) {
    $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
    $list = @()
    for ($i = 0; $i -lt 3; $i++) {
        $p = [ordered]@{ name = $names[$i]; groupsPath = "%APPDATA%\PowerPane\Profiles\$($names[$i])\Groups"; recentsMaxCount = 15; sidebarWidthPx = 220 }
        if ($Hidden[$i]) { $p.hiddenFromRow = $true }
        $list += [pscustomobject]$p
    }
    foreach ($kv in @(@('profiles', $list), @('activeProfile', $Active), @('showProfileTabs', $true), @('profileTabsAutoHide', $false))) {
        if ($s.PSObject.Properties[$kv[0]]) { $s.($kv[0]) = $kv[1] } else { $s | Add-Member -NotePropertyName $kv[0] -NotePropertyValue $kv[1] }
    }
    [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding $false))
}

# Chips are the pane's own text elements. Settings is closed while this runs, so a PowerPane-owned
# element with a profile's name is a chip.
function Get-Chips { @($names | Where-Object { (Count-PaneName $_) -gt 0 }) }

function Run-Case([string]$Label, [bool[]]$Hidden, [int]$Active, [string[]]$Expect) {
    "==== $Label"
    if (Get-Process PowerPane -ErrorAction SilentlyContinue) { Stop-Pane }
    Set-Profiles $Hidden $Active
    # With one profile left there is no row, so wait for the pane's gear instead of a chip.
    Start-Pane 10 $(if ($Expect.Count) { $Expect[0] } else { 'Settings' })
    $chips = Get-Chips
    Check "$Label shows chips [$($Expect -join ', ')]" ((Join-Order $chips) -eq (Join-Order $Expect)) "saw [$($chips -join ', ')]"
    Save-Screen "prow-$($Label -replace '\W', '-')"
}

if (-not (Get-ExplorerWindow) -or (Get-ExplorerWindow) -eq [IntPtr]::Zero) { Start-Process explorer.exe 'C:\'; Start-Sleep -Seconds 4 }

Run-Case 'none hidden' @($false, $false, $false) 0 @('Alphaprof', 'Betaprof', 'Gammaprof')
Run-Case 'gamma hidden' @($false, $false, $true) 0 @('Alphaprof', 'Betaprof')
Run-Case 'active beta hidden' @($false, $true, $true) 1 @('Alphaprof', 'Betaprof')
Run-Case 'only active left' @($false, $true, $true) 0 @()

# Live: from "gamma hidden", show Gamma again from its Settings page.
Run-Case 'before switch' @($false, $false, $true) 0 @('Alphaprof', 'Betaprof')
[void](Click-Name 'Settings'); Start-Sleep -Seconds 4
[void](Click-Name 'Groups & profiles'); Start-Sleep -Seconds 2
$open = Find-InPane 'Open profile Gammaprof' 5
if ($open) { Click-Element $open; Start-Sleep -Seconds 2 } else { Check 'Gammaprof card found' $false '' }
$state = Get-ToggleState 'Show Gammaprof in the profile row'
Check 'switch reads Off for the hidden profile' ($state -eq 'Off') "state $state"
$t = Find-InPane 'Show Gammaprof in the profile row' 3
if ($t) { try { $t.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() } catch { Note "toggle failed: $_" } }
Start-Sleep -Seconds 3
Save-Screen 'prow-settings-after-switch'
$saved = (Get-Content $settingsPath -Raw | ConvertFrom-Json).profiles | Where-Object { $_.name -eq 'Gammaprof' }
Check 'settings.json no longer hides Gammaprof' (-not $saved.hiddenFromRow) ''

# Close Settings so its own Gammaprof text does not count as a chip.
$root = [System.Windows.Automation.AutomationElement]::RootElement
foreach ($proc in @(Get-Process PowerPane -ErrorAction SilentlyContinue)) {
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $proc.Id
    foreach ($w in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $c)) {
        if ($w.Current.Name -like '*Settings*') { try { $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { } }
    }
}
Start-Sleep -Seconds 2
$chips = Get-Chips
Check 'pane shows Gammaprof again without a restart' ((Join-Order $chips) -eq (Join-Order @('Alphaprof', 'Betaprof', 'Gammaprof'))) "saw [$($chips -join ', ')]"
Save-Screen 'prow-live'
"RESULT fails=$script:fails"
