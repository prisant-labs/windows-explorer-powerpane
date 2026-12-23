# Runs the Sandbox regression suite (tests\ui\suite.txt) against one PowerPane build and prints one
# verdict. It starts a Windows Sandbox, runs each job through the inbox the kit's job loop reads,
# puts the demo world back between jobs (kit\reset-world.ps1), and stops the Sandbox at the end.
# A job that hangs blocks the Sandbox's job loop, so after a timeout the runner restarts the Sandbox
# and goes on with the next job. Logs, screenshots and summary.md go to <OutDir>\<run>\.
#
# Usage:  pwsh -File tests\ui\sandbox\run-suite.ps1 -Dev
#         pwsh -File tests\ui\sandbox\run-suite.ps1 -Exe <path to PowerPane.exe> -Label pre-312
#         pwsh -File tests\ui\sandbox\run-suite.ps1 -Dev -Only dialog-narrow-311,tabs
#         pwsh -File tests\ui\sandbox\run-suite.ps1 -Rescore tests\ui\out\runs\<run folder>
#
# Starting the Sandbox opens its window on the desktop. Only one Sandbox can run at a time, so the
# runner refuses to start while one is running; it may belong to someone else.
param([string]$Exe, [switch]$Dev, [string[]]$Only, [string]$Label, [switch]$Keep, [string]$Rescore,
      [string]$Suite, [string]$OutDir)
$ErrorActionPreference = 'Stop'
$ui = Split-Path $PSScriptRoot -Parent
$repo = Split-Path (Split-Path $ui -Parent) -Parent
# The rules that read the lists and the logs are checked before a Sandbox opens for half an hour.
& (Join-Path $ui 'common\selftest.ps1')
if ($LASTEXITCODE -ne 0) { throw 'The suite''s own rules failed their self-test; see the list above.' }
. (Join-Path $ui 'common\suite-list.ps1')
. (Join-Path $ui 'common\app-log.ps1')
if (-not $Suite) { $Suite = Join-Path $ui 'suite.txt' }
if (-not $OutDir) { $OutDir = Join-Path $ui 'out\runs' }
if ($Dev) { $Exe = Join-Path $repo 'PowerPane\bin\x64\Release\PowerPane.exe' }
if (-not $Rescore -and (-not $Exe -or -not (Test-Path $Exe))) { throw "Pass -Dev or -Exe with an existing PowerPane.exe (got '$Exe')." }
if ($Exe) { $Exe = (Resolve-Path $Exe).Path }
$io = Join-Path $ui 'out\stage\io'
$inbox = Join-Path $io 'inbox'
$outIo = Join-Path $io 'out'

function Test-SandboxRunning { [bool](Get-Process WindowsSandbox, WindowsSandboxClient, WindowsSandboxRemoteSession -ErrorAction SilentlyContinue) }
if (-not $Rescore -and (Test-SandboxRunning)) { throw 'A Windows Sandbox is already running, maybe for someone else. Close it first.' }

$jobs = Read-SuiteList $Suite $ui $Only

if ($Rescore) {
    # Re-reads the logs of an earlier run with the current suite list, without starting a Sandbox.
    $old = (Resolve-Path $Rescore).Path
    $rows = @()
    foreach ($job in $jobs) {
        $log = Get-ChildItem $old -Filter ('*-' + $job.Name + '.log') | Where-Object { $_.Name -notlike '*-reset.log' } | Select-Object -First 1
        $v = if ($log) { Get-Verdict (Get-Content $log.FullName -Raw) $job } else { [pscustomobject]@{ Verdict = 'MISSING'; Passes = 0; Fails = 0; Known = 0; Errors = 0; FirstFail = 'no log' } }
        $rows += [pscustomobject]@{ Job = $job.Name; Verdict = $v.Verdict; Passes = $v.Passes; Fails = $v.Fails; Known = $v.Known; Errors = $v.Errors; FirstFail = $v.FirstFail }
    }
    $rows | Format-Table Job, Verdict, Passes, Fails, Known, Errors, FirstFail -AutoSize | Out-String -Width 250 | Write-Output
    $overall = Get-SuiteOverall $rows
    "RESCORE: $overall for $old"
    if ($overall -like 'FAIL*') { exit 1 } else { exit 0 }
}

$stamp = Get-Date -Format 'yyyy-MM-dd-HHmm'
$runDir = Join-Path $OutDir ("$stamp-suite" + $(if ($Label) { "-$Label" } else { '' }))
New-Item -ItemType Directory -Force $runDir | Out-Null

function Start-Suite-Sandbox {
    for ($try = 1; $try -le 3; $try++) {
        try {
            & (Join-Path $PSScriptRoot 'start.ps1') -Exe $Exe | Out-Host
            # start.ps1 stages a new exchange folder. This keeps an app log from before a restart out of
            # the next job's folder even if that ever changes.
            Clear-LatestAppLogs $outIo
            return
        }
        catch {
            # After stop.ps1, Windows can hold the staged kit folder for a few seconds.
            "start attempt $try failed: $($_.Exception.Message)" | Out-Host
            if (Test-SandboxRunning) { & (Join-Path $PSScriptRoot 'stop.ps1') | Out-Null }
            Start-Sleep -Seconds 10
        }
    }
    throw 'The Sandbox did not start after three attempts.'
}
function Stop-Suite-Sandbox {
    & (Join-Path $PSScriptRoot 'stop.ps1') | Out-Null
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-SandboxRunning) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
    Start-Sleep -Seconds 5
}
# Moves screenshots written since $Since into the run folder, so start.ps1 never sweeps them elsewhere.
function Save-Shots([datetime]$Since, [string]$Prefix) {
    Get-ChildItem $outIo -Filter *.png -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $Since.AddSeconds(-2) } |
        ForEach-Object { Move-Item $_.FullName (Join-Path $runDir "$Prefix-$($_.Name)") -Force }
}
# Drops one script in the inbox and waits for its .done file. Returns the log text, or $null on a timeout.
function Invoke-SandboxJob([string]$Name, [string]$File, [int]$TimeoutSec) {
    $done = Join-Path $outIo "$Name.done"
    Remove-Item $done, (Join-Path $outIo "$Name.log") -ErrorAction SilentlyContinue
    Copy-Item $File (Join-Path $inbox "$Name.ps1")
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while (-not (Test-Path $done) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    if (-not (Test-Path $done)) { return $null }
    $log = Join-Path $outIo "$Name.log"
    if (Test-Path $log) { return (Get-Content $log -Raw) } else { return '' }
}

"Suite: $($jobs.Count) job(s) against $Exe (file version $((Get-Item $Exe).VersionInfo.FileVersion))"
"Run folder: $runDir"
$started = Get-Date
Start-Suite-Sandbox
$resetFile = Join-Path $ui 'kit\reset-world.ps1'
$fresh = $true
$rows = @()
$n = 0
$tag = ''
foreach ($job in $jobs) {
    $n++
    $ended = $tag
    $tag = Get-JobTag $n $job.Name
    if (-not $fresh) {
        $resetLog = Invoke-SandboxJob "$tag-reset" $resetFile 150
        if ($null -eq $resetLog) {
            "reset before $($job.Name) timed out; restarting the Sandbox"
        } else {
            Set-Content (Join-Path $runDir "$tag-reset.log") $resetLog
            # A window that would not close can fail the next job, which then looks like the app's fault.
            ($resetLog -join "`n") -split '\r?\n' | Where-Object { $_ -match ', [1-9]\d* still open$' } | ForEach-Object { "before $($job.Name): $_" }
        }
        Receive-AppLogs $outIo $runDir $ended (Get-AppLogLoss 'reset' ($null -eq $resetLog) $true)
        if ($null -eq $resetLog) { Stop-Suite-Sandbox; Start-Suite-Sandbox }
    }
    $t0 = Get-Date
    "[$n/$($jobs.Count)] $($job.Name) (timeout $($job.Timeout) s)"
    $text = Invoke-SandboxJob $tag $job.File $job.Timeout
    $secs = [int]((Get-Date) - $t0).TotalSeconds
    Save-Shots $t0 $tag
    # The restart below discards the app's data, and no reset runs first to save its logs.
    $lost = Get-AppLogLoss 'job' ($null -eq $text) $true
    if ($lost) { Receive-AppLogs $outIo $runDir $tag $lost }
    if ($null -eq $text) {
        $partial = Join-Path $outIo "$tag.log"
        if (Test-Path $partial) { Copy-LogAsUtf8 $partial (Join-Path $runDir "$tag.log") }
        $v = New-TimeoutVerdict $job.Timeout
        "  TIMEOUT; restarting the Sandbox"
        Stop-Suite-Sandbox; Start-Suite-Sandbox
        $fresh = $true
    } else {
        Set-Content (Join-Path $runDir "$tag.log") $text
        $v = Get-Verdict $text $job
        $fresh = $false
    }
    "  $($v.Verdict)  passes=$($v.Passes) fails=$($v.Fails) known=$($v.Known) errors=$($v.Errors) $($secs) s $(if ($v.FirstFail) { '| ' + $v.FirstFail })"
    # A report only. It says that a real mouse crossed the Sandbox window, which can fail a job.
    if ($text) { $text -split '\r?\n' | Where-Object { $_ -match '^\s*NOTE  the pointer was moved from outside' } | ForEach-Object { "  $($_.Trim())" } }
    $rows += [pscustomobject]@{ Job = $job.Name; Tag = $tag; Verdict = $v.Verdict; Passes = $v.Passes; Fails = $v.Fails; Known = $v.Known; Errors = $v.Errors; Seconds = $secs; FirstFail = $v.FirstFail }
}
# No reset follows the last job, so its logs are saved here. If that job timed out, its logs are already
# lost, and the Sandbox is a new one that holds nothing of it.
if (-not $lost) {
    # The kit's script reads this file: a Sandbox kept open keeps its app running too.
    if ($Keep) { Set-Content (Join-Path $io 'keep-app.txt') 'run-suite.ps1 -Keep' }
    $saveLog = Invoke-SandboxJob '99-app-logs' (Join-Path $ui 'kit\save-app-logs.ps1') 90
    if ($null -ne $saveLog) { Set-Content (Join-Path $runDir '99-app-logs.log') $saveLog }
    Receive-AppLogs $outIo $runDir $tag (Get-AppLogLoss 'save' ($null -eq $saveLog) $true)
}
if (-not $Keep) { Stop-Suite-Sandbox }

$overall = Get-SuiteOverall $rows
$minutes = [Math]::Round(((Get-Date) - $started).TotalMinutes, 1)
Format-SuiteSummary "Sandbox suite run $stamp" $Exe $Label $minutes $overall $rows | Set-Content (Join-Path $runDir 'summary.md') -Encoding UTF8
# A report only, added after the verdict above is settled.
Add-AppLogSummary { Read-AppLogs $runDir $rows.Tag } @(Join-Path $runDir 'summary.md')
''
$rows | Format-Table Job, Verdict, Passes, Fails, Known, Errors, Seconds -AutoSize | Out-String | Write-Output
"SUITE: $overall in $minutes min. Summary: $(Join-Path $runDir 'summary.md')"
if ($overall -like 'FAIL*') { exit 1 } else { exit 0 }
