# Suite job for #385: a settings.json that starts with a byte-order mark loads as it is, and one that cannot be
# read is kept when PowerPane replaces it with the default settings. A build before 4.10.2 fails the first
# section, and loses the damaged file in the second.
#   pwsh -File tests\ui\sandbox\job.ps1 -Name settingsunreadable -File tests\ui\jobs\settings-unreadable.ps1 -TimeoutSec 240
. C:\PowerPaneKit\helpers.ps1
. C:\PowerPaneIO\lib\pane.ps1
. C:\PowerPaneKit\suite-lib.ps1
$data = Join-Path $env:APPDATA 'PowerPane'
$settingsPath = "$data\settings.json"
$kept = "$data\settings.json.unreadable"
$log = "$data\Logs\debug.log"
$switch = 'Let keyboard shortcuts open pinned folders'

function Read-New([int]$From) { @(Get-Content $log -ErrorAction SilentlyContinue | Select-Object -Skip $From) }
function Get-Lines { @(Get-Content $log -ErrorAction SilentlyContinue).Count }
# Turns on a switch in Settings, which makes PowerPane save.
function Save-AChange {
    [void](Click-Name 'Settings'); [void](Find-InPane 'Keyboard and mouse' 20)
    [void](Click-Name 'Keyboard and mouse')
    if (-not (Find-InPane $switch 10)) { return $false }
    $c = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $switch
    foreach ($el in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)) {
        try { $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Seconds 2; return $true } catch { }
    }
    return $false
}

Stop-Pane
if (Test-Path $kept) { Remove-Item $kept -Force }
$good = Get-Content $settingsPath -Raw | ConvertFrom-Json
foreach ($p in @($good.profiles)) { $p.recentsMaxCount = 27 }
$json = $good | ConvertTo-Json -Depth 20

'== 1. a file that starts with a byte-order mark =='
[IO.File]::WriteAllText($settingsPath, $json, (New-Object Text.UTF8Encoding $true))
Check 'setup: the file starts with the mark' ([IO.File]::ReadAllBytes($settingsPath)[0] -eq 0xEF)
$from = Get-Lines
Start-Pane
$new = Read-New $from
Check 'the log has no failed settings load' (-not ($new -match 'settings load failed'))
Check 'a change in Settings is saved' (Save-AChange)
$after = Get-Content $settingsPath -Raw | ConvertFrom-Json
Check 'the choices in the file survive the save' ($after.profiles[0].recentsMaxCount -eq 27) "recentsMaxCount $($after.profiles[0].recentsMaxCount)"
Check 'nothing was kept, because the file was read' (-not (Test-Path $kept))

'== 2. a file that is cut short =='
Stop-Pane
$cut = $json.Substring(0, [int]($json.Length / 2))
[IO.File]::WriteAllText($settingsPath, $cut, (New-Object Text.UTF8Encoding $false))
$from = Get-Lines
# Windows shows the notice about 5 to 10 s after the start, so the picture is taken before the usual wait.
Start-Process $script:Exe; Start-Sleep -Seconds 7
Save-Screen 'settings-unreadable-01-notice'
Set-ExplorerMaximized
Wait-PaneShown
$new = Read-New $from
Check 'PowerPane starts, and the log says that the load failed' ([bool]($new -match 'settings load failed, using defaults'))
Check 'it told the user' ([bool]($new -match 'settings notice: '))
$text = if (Test-Path $settingsPath) { [IO.File]::ReadAllText($settingsPath) } else { '' }
Check 'the file is untouched or already kept' ($text -eq $cut -or ((Test-Path $kept) -and [IO.File]::ReadAllText($kept) -eq $cut))
Check 'a change in Settings is saved' (Save-AChange)
Save-Screen 'settings-unreadable-02-after-save'
Check 'the old file is kept beside the new one' ((Test-Path $kept) -and [IO.File]::ReadAllText($kept) -eq $cut)
$readable = $false
try { $readable = [bool](Get-Content $settingsPath -Raw | ConvertFrom-Json).groupsPath } catch { }
Check 'the new file is readable' $readable
Stop-Pane
if (Test-Path $kept) { Remove-Item $kept -Force }
Write-Result
