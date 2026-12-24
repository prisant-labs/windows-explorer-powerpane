# Runs a suite list (tests\ui\ci.txt by default) directly on a GitHub-hosted Windows runner, for the
# ui-smoke and ui-probe workflows. A hosted runner is a throwaway machine with an interactive desktop,
# so the jobs run on its desktop instead of in Windows Sandbox. The jobs, the demo world and the verdict
# rules are the same ones the Sandbox suite uses; only the transport differs.
#
# Usage (from .github\workflows\ui-smoke.yml, which runs the list in parts, each on a runner of its own):
#   pwsh -File tests\ui\ci\run-on-runner.ps1 -Exe <the built app> -OutDir $env:RUNNER_TEMP\ui-smoke -Shard <k> -Of <n>
# Without -Shard and -Of it runs the whole list. Get-SuitePlan in common\suite-list.ps1 says which jobs a
# part holds.
# From .github\workflows\ui-probe.yml, to try jobs that are not in ci.txt yet:
#   pwsh -File tests\ui\ci\run-on-runner.ps1 -Exe <exe> -Probe -Only tab-style,tabs -Repeat 3
#
# It refuses to run anywhere but a GitHub-hosted runner, because it deletes PowerPane's data and
# drives the desktop. Exits 1 when any job does not pass.
param([Parameter(Mandatory)][string]$Exe, [string]$List, [string]$OutDir, [string[]]$Only, [string]$Label,
      [switch]$Probe, [ValidateRange(1, 5)][int]$Repeat = 1, [int]$Shard = 1, [int]$Of = 1)
$ErrorActionPreference = 'Stop'
$ui = Split-Path $PSScriptRoot -Parent
. (Join-Path $ui 'kit\guard.ps1')
if ($env:USERNAME -eq 'WDAGUtilityAccount') { throw 'Inside Windows Sandbox, use the kit''s own job loop (sandbox\run-suite.ps1 on the host).' }
. (Join-Path $ui 'common\suite-list.ps1')
. (Join-Path $ui 'common\app-log.ps1')
if (-not $List) { $List = Join-Path $ui 'ci.txt' }
if (-not $OutDir) { $OutDir = Join-Path $env:RUNNER_TEMP 'ui-smoke' }
$Exe = (Resolve-Path $Exe).Path
$from = Split-Path $List -Leaf
if ($Probe) {
    $jobs = @(Read-ProbeList $List (Join-Path $ui 'suite.txt') $ui $Only)
    $from += ', then suite.txt without known patterns'
} else { $jobs = Read-SuiteList $List $ui $Only }
$jobs = @(Expand-SuiteRepeat $jobs $Repeat)
if ($PSBoundParameters.ContainsKey('Shard') -ne $PSBoundParameters.ContainsKey('Of')) { throw 'Pass -Shard and -Of together.' }
if ($Of -gt 1 -and ($Probe -or $Repeat -gt 1)) { throw 'A part is a share of a whole list, so it goes with neither -Probe nor -Repeat.' }
$plan = @(Get-SuitePlan $jobs $Shard $Of)
$share = if ($Of -gt 1) { ", part $Shard of $Of" } else { '' }
New-Item -ItemType Directory -Force $OutDir | Out-Null
# What the job that joins the parts reads. Written now, so that a part that stops early is still known.
$part = [pscustomobject]@{ Shard = $Shard; Of = $Of; Finished = $false; Build = (Get-BuildNote $Exe); Hash = (Get-BuildHash $Exe)
    Runner = ''; Minutes = 0; Rows = @() }
if (-not $plan.Count) {
    # A very long job can leave the part before it empty. That is a finished part with nothing to run.
    $part.Finished = $true
    Save-SuitePart $OutDir $part
    "Part $Shard of $Of holds no job."
    exit 0
}
Save-SuitePart $OutDir $part

# Stage the same folders the Sandbox maps, so every job and library path works unchanged.
$kit = 'C:\PowerPaneKit'
$io = 'C:\PowerPaneIO'
$outIo = Join-Path $io 'out'
foreach ($d in $kit, $io) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
New-Item -ItemType Directory -Force (Join-Path $kit 'app'), $outIo, (Join-Path $io 'inbox'), (Join-Path $io 'lib') | Out-Null
Copy-Item (Join-Path $ui 'kit\*.ps1') $kit
Copy-Item (Join-Path $ui 'lib\*.ps1') (Join-Path $io 'lib')
Copy-Item $Exe (Join-Path $kit 'app')
if (Test-Path "$Exe.config") { Copy-Item "$Exe.config" (Join-Path $kit 'app') }
$app = [IO.Path]::GetFileNameWithoutExtension($Exe)
Set-Content (Join-Path $kit 'app-name.txt') $app -Encoding ASCII

# Runs one script under Windows PowerShell 5.1, the host the jobs are written for, with every output
# stream in its log, as the Sandbox's job loop does. Returns the log text, or $null on a timeout. A
# hung job's whole process tree is killed, because no Sandbox restart can clear it here.
function Invoke-RunnerJob([string]$Name, [string]$File, [int]$TimeoutSec) {
    $run = Join-Path $outIo "$Name.ps1"
    $log = Join-Path $outIo "$Name.log"
    Copy-Item $File $run -Force
    Remove-Item $log -ErrorAction SilentlyContinue
    $p = Start-Process powershell.exe -PassThru -WindowStyle Hidden -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', "& '$run' *> '$log'")
    if (-not $p.WaitForExit($TimeoutSec * 1000)) {
        & taskkill.exe /T /F /PID $p.Id 2>&1 | Out-Null
        return $null
    }
    if (Test-Path $log) { return (Get-Content $log -Raw) } else { return '' }
}
function Save-Shots([datetime]$Since, [string]$Prefix) {
    Get-ChildItem $outIo -Filter *.png -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $Since.AddSeconds(-2) } |
        ForEach-Object { Move-Item $_.FullName (Join-Path $OutDir "$Prefix-$($_.Name)") -Force }
}

$os = Get-CimInstance Win32_OperatingSystem
Add-Type -AssemblyName System.Windows.Forms
$screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
$part.Runner = "Runner: $($os.Caption) build $($os.BuildNumber), screen $($screen.Width)x$($screen.Height)."
"Runner: $($os.Caption) build $($os.BuildNumber), screen $($screen.Width)x$($screen.Height), session $((Get-Process -Id $PID).SessionId)"
$count = if ($Of -gt 1) { "$($plan.Count) of $($jobs.Count)" } else { "$($jobs.Count)" }
"Suite: $count job(s) from $from$share against $app $((Get-Item $Exe).VersionInfo.FileVersion)"
$started = Get-Date

$world = Invoke-RunnerJob '00-world' (Join-Path $ui 'kit\build-world.ps1') 180
Set-Content (Join-Path $OutDir '00-world.log') $world
if ($null -eq $world -or $world -notmatch 'running: True') { throw "The demo world did not start. Log: $world" }

$rows = @()
$n = 0
$tag = ''
foreach ($step in $plan) {
    $n++
    $job = $step.Job
    $tag = $step.Tag
    if ($step.Reset) {
        $resetLog = Invoke-RunnerJob "$tag-reset" (Join-Path $ui 'kit\reset-world.ps1') 150
        Set-Content (Join-Path $OutDir "$tag-reset.log") $(if ($null -eq $resetLog) { 'reset timed out' } else { $resetLog })
        # A window that would not close can fail the next job, which then looks like the app's fault.
        ($resetLog -join "`n") -split '\r?\n' | Where-Object { $_ -match ', [1-9]\d* still open$' } | ForEach-Object { "before $($job.Name): $_" }
        # Also after a timeout of the job or of this reset: the machine is the same one, so what the kit
        # saved is still the log of the job that ended. A reset that stopped before it deleted the app's
        # data leaves those lines at the start of the next job's log too.
        Receive-AppLogs $outIo $OutDir $step.Ended (Get-AppLogLoss 'reset' ($null -eq $resetLog) $false)
    }
    $t0 = Get-Date
    "[$n/$($plan.Count)] $($job.Name) (timeout $($job.Timeout) s)"
    $text = Invoke-RunnerJob $tag $job.File $job.Timeout
    $secs = [int]((Get-Date) - $t0).TotalSeconds
    Save-Shots $t0 $tag
    $partial = Join-Path $outIo "$tag.log"
    if (Test-Path $partial) { Copy-LogAsUtf8 $partial (Join-Path $OutDir "$tag.log") }
    $v = if ($null -eq $text) { New-TimeoutVerdict $job.Timeout } else { Get-Verdict $text $job }
    "  $($v.Verdict)  passes=$($v.Passes) fails=$($v.Fails) known=$($v.Known) errors=$($v.Errors) $($secs) s $(if ($v.FirstFail) { '| ' + $v.FirstFail })"
    # A report only, as in the Sandbox runner.
    $saved = Join-Path $OutDir "$tag.log"
    if (Test-Path $saved) { Get-RunNotes (Get-Content $saved -Raw) | ForEach-Object { "  $_" } }
    $rows += [pscustomobject]@{ Job = $job.Name; Tag = $tag; Verdict = $v.Verdict; Passes = $v.Passes; Fails = $v.Fails; Known = $v.Known; Errors = $v.Errors; Seconds = $secs; FirstFail = $v.FirstFail }
    $part.Rows = $rows
    $part.Minutes = [Math]::Round(((Get-Date) - $started).TotalMinutes, 1)
    Save-SuitePart $OutDir $part
}

# No reset follows the last job, so the kit closes the app and saves that job's logs here.
$saveLog = Invoke-RunnerJob '99-app-logs' (Join-Path $ui 'kit\save-app-logs.ps1') 90
Set-Content (Join-Path $OutDir '99-app-logs.log') $(if ($null -eq $saveLog) { 'saving the app logs timed out' } else { $saveLog })
Receive-AppLogs $outIo $OutDir $tag (Get-AppLogLoss 'save' ($null -eq $saveLog) $false)

$overall = Get-SuiteOverall $rows
$minutes = [Math]::Round(((Get-Date) - $started).TotalMinutes, 1)
$part.Minutes = $minutes
$part.Finished = $true
Save-SuitePart $OutDir $part
$title = if ($Probe) { 'UI probe of chosen jobs on a GitHub-hosted runner' } else { "UI smoke run on a GitHub-hosted runner$share" }
$md = Format-SuiteSummary $title $Exe $Label $minutes $overall $rows
$md += @('', $part.Runner)
$md | Set-Content (Join-Path $OutDir 'summary.md') -Encoding UTF8
if ($env:GITHUB_STEP_SUMMARY) { $md | Add-Content $env:GITHUB_STEP_SUMMARY -Encoding UTF8 }
# A report only, added after the verdict above is settled.
Add-AppLogSummary { Read-AppLogs $OutDir $rows.Tag } @((Join-Path $OutDir 'summary.md'), $env:GITHUB_STEP_SUMMARY)
''
$rows | Format-Table Job, Verdict, Passes, Fails, Known, Errors, Seconds -AutoSize | Out-String | Write-Output
# A probe or a part never prints the SUITE line, which stands for the whole list.
$line = if ($Probe) { 'PROBE' } elseif ($Of -gt 1) { "PART $Shard of $Of" } else { 'SUITE' }
"${line}: $overall in $minutes min."
if ($overall -like 'FAIL*') { exit 1 } else { exit 0 }
