# Shared by sandbox\run-suite.ps1, ci\run-on-runner.ps1 and ci\merge-shards.ps1: reads a suite list,
# scores a job's log, splits a list into parts and judges them, and writes the run summary. Both runners
# must read a job the same way, so the rules live here once. Runs on the host or the runner, never inside
# a job. Works in PowerShell 7 and Windows PowerShell 5.1.

# pwsh -File passes "-Only a,b" as the single string "a,b", so it is split here.
function Split-JobNames([string[]]$Only) {
    $Only | ForEach-Object { "$_".Split(',') } | ForEach-Object { $_.Trim() } | Where-Object { $_ }
}

# A suite list has one job per line: name | script | timeout in seconds | fail pattern | pass pattern |
# known pattern. Columns are separated by a "|" with a space on each side, so a pattern may use "|"
# without spaces for alternation. A "-" leaves a column empty. Lines starting with # are notes.
# Script paths are relative to tests\ui. A name in -Only that the list does not hold throws, because a
# run that quietly left out a misspelled job would still end in SUITE: PASS.
function Read-SuiteList([string]$Path, [string]$Root, [string[]]$Only) {
    $jobs = foreach ($line in Get-Content $Path) {
        if ($line -match '^\s*(#|$)') { continue }
        $f = @($line -split '\s+\|\s+' | ForEach-Object { $_.Trim() })
        $f = @($f | ForEach-Object { if ($_ -eq '-') { '' } else { $_ } })
        [pscustomobject]@{ Name = $f[0]; File = (Join-Path $Root $f[1]); Timeout = [int]$f[2]
            FailPattern = $(if ($f.Count -gt 3) { $f[3] } else { '' }); PassPattern = $(if ($f.Count -gt 4) { $f[4] } else { '' })
            KnownPattern = $(if ($f.Count -gt 5) { $f[5] } else { '' }) }
    }
    if ($Only) {
        $Only = @(Split-JobNames $Only)
        $unknown = @($Only | Where-Object { @($jobs | ForEach-Object { $_.Name }) -notcontains $_ })
        if ($unknown.Count) { throw "No job named $($unknown -join ', ') in $(Split-Path $Path -Leaf)." }
        $jobs = @($jobs | Where-Object { $Only -contains $_.Name })
    }
    if (-not $jobs) { throw 'No suite jobs selected.' }
    foreach ($j in $jobs) { if (-not (Test-Path $j.File)) { throw "Suite job $($j.Name): $($j.File) is missing." } }
    return @($jobs)
}

# The jobs of a probe, which tries jobs on the runner before they join ci.txt. A job comes from ci.txt when
# it is there. Otherwise it comes from suite.txt without its known pattern, because a failure that is
# accepted in the Sandbox must not pass on the runner. The names are required: a probe that ran the whole
# list by accident would hold a runner for hours.
function Read-ProbeList([string]$CiList, [string]$SuiteList, [string]$Root, [string[]]$Only) {
    $names = @(Split-JobNames $Only | Select-Object -Unique)
    if (-not $names.Count) { throw 'A probe needs the names of its jobs. Pass them with -Only.' }
    $ci = Read-SuiteList $CiList $Root $null
    $suite = Read-SuiteList $SuiteList $Root $null
    $unknown = @($names | Where-Object { $ci.Name -notcontains $_ -and $suite.Name -notcontains $_ })
    if ($unknown.Count) { throw "No job named $($unknown -join ', ') in $(Split-Path $CiList -Leaf) or $(Split-Path $SuiteList -Leaf)." }
    foreach ($name in $names) {
        $job = $ci | Where-Object { $_.Name -eq $name } | Select-Object -First 1
        if (-not $job) {
            $job = $suite | Where-Object { $_.Name -eq $name } | Select-Object -First 1
            $job.KnownPattern = ''
        }
        $job
    }
}

# Lists each job as many times as it should run, as "tabs #1", "tabs #2". Each repeat is a row of its own,
# so one failed repeat fails the run.
function Expand-SuiteRepeat($Jobs, [int]$Repeat) {
    foreach ($job in $Jobs) {
        if ($Repeat -le 1) { $job; continue }
        for ($i = 1; $i -le $Repeat; $i++) { $copy = $job.PSObject.Copy(); $copy.Name = "$($job.Name) #$i"; $copy }
    }
}

# The start of every file name a job leaves in the run folder, such as 07-settings or 02-tabs-2.
function Get-JobTag([int]$Number, [string]$Name) { '{0:00}-{1}' -f $Number, ($Name -replace ' #', '-') }

# The ui-smoke workflow splits its list into unbroken parts and runs each part on a runner of its own. The
# split reads only the timeout column, so no job name is written down anywhere else and a new job always
# lands in a part: a job belongs to the part that holds the middle of its timeout range.
#
# Returns the steps of one part, in order. Number counts from the start of the whole list, so a job's file
# names do not depend on the split. Reset and Ended count from the start of the part, because each part is
# a new machine: its first job needs no reset, and no job ran before it. One part of one is the whole list.
function Get-SuitePlan($Jobs, [int]$Shard = 1, [int]$Of = 1) {
    if ($Of -lt 1 -or $Shard -lt 1 -or $Shard -gt $Of) { throw "There is no part $Shard of $Of." }
    $total = ($Jobs | Measure-Object Timeout -Sum).Sum
    $before = 0; $number = 0; $ended = ''
    foreach ($job in $Jobs) {
        $number++
        # Twice the middle over twice the total, so that no half second has to be rounded.
        $part = [Math]::Floor((2 * $before + $job.Timeout) * $Of / (2 * $total)) + 1
        $before += $job.Timeout
        if ($part -ne $Shard) { continue }
        $tag = Get-JobTag $number $job.Name
        [pscustomobject]@{ Job = $job; Number = $number; Tag = $tag; Reset = ($ended -ne ''); Ended = $ended }
        $ended = $tag
    }
}

# What one part leaves for the job that joins them: part.json in its run folder. The runner writes it before
# the first job and again after each one, so a part that is stopped still leaves the rows it had.
function Save-SuitePart([string]$RunDir, $Part) {
    New-Item -ItemType Directory -Force $RunDir | Out-Null
    ConvertTo-Json -InputObject $Part -Depth 4 | Set-Content (Join-Path $RunDir 'part.json') -Encoding UTF8
}

# The parts found under a folder, in part order, each with the folder it was found in. A part is found by
# its file, not by a folder name: the download action gives each artifact a folder of its own, except when
# there is only one. A file that cannot be read is left out, so its part counts as missing.
function Read-SuiteParts([string]$Dir) {
    if (-not (Test-Path $Dir)) { return }
    $found = foreach ($file in Get-ChildItem $Dir -Recurse -File -Filter part.json) {
        try {
            $part = Get-Content $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json -ErrorAction Stop
            $part | Add-Member -NotePropertyName Dir -NotePropertyValue $file.DirectoryName -PassThru
        } catch { Write-Warning "$($file.FullName) cannot be read, so its part counts as missing: $($_.Exception.Message)" }
    }
    $found | Sort-Object Shard
}

# Everything that keeps a split run from passing, one line each. No line means it passed. $BuildResult and
# $ShardResult say how GitHub ended the workflow's other jobs, and anything but 'success' counts, because a
# skipped or cancelled job must never read as a pass. The rows are then checked on their own: every job of
# the list needs exactly one, and it must be a PASS, which a job with only accepted known failures is.
function Get-ShardProblems($Jobs, $Reported, [string]$BuildResult, [string]$ShardResult) {
    if ($BuildResult -ne 'success') { "The build job ended as '$BuildResult', not 'success'." }
    if ($ShardResult -ne 'success') { "The ui-shard parts ended as '$ShardResult', not 'success'." }
    $found = @($Reported | Where-Object { $_ })
    if (-not $found.Count) { 'There is no part with a result.' }
    else {
        $counts = @($found | ForEach-Object { $_.Of } | Sort-Object -Unique)
        if ($counts.Count -gt 1) { "The parts disagree on how many parts there are: $($counts -join ', ')." }
        $of = $counts[-1]
        foreach ($k in 1..$of) {
            $mine = @($found | Where-Object { $_.Shard -eq $k })
            if (-not $mine.Count) { "Part $k of $of left no result." }
            elseif ($mine.Count -gt 1) { "Part $k of $of has $($mine.Count) results." }
            elseif (-not $mine[0].Finished) { "Part $k of $of did not finish." }
        }
        foreach ($part in $found) {
            if ($part.Shard -lt 1 -or $part.Shard -gt $of) { "There is a result for part $($part.Shard) of $of." }
        }
        $builds = @($found | ForEach-Object { $_.Hash } | Sort-Object -Unique)
        if ($builds.Count -gt 1) { "The parts tested different builds: SHA-256 starts $($builds -join ' and ')." }
    }
    $rows = @($found | ForEach-Object { $_.Rows } | Where-Object { $_ })
    foreach ($job in $Jobs) {
        $mine = @($rows | Where-Object { $_.Job -eq $job.Name })
        if (-not $mine.Count) { "The job $($job.Name) has no row." }
        elseif ($mine.Count -gt 1) { "The job $($job.Name) has $($mine.Count) rows." }
    }
    $listed = @($Jobs | ForEach-Object { $_.Name })
    foreach ($row in $rows) {
        if ($listed -notcontains $row.Job) { "There is a row for $($row.Job), which the list does not hold." }
        if ($row.Verdict -ne 'PASS') { "$($row.Job): $($row.Verdict). $($row.FirstFail)".Trim() }
    }
}

# Reads a job's verdict from its log. A RESULT line decides; otherwise FAIL and PASS lines, plus the
# suite list's own patterns for jobs that predate those lines. A FAIL line that matches the job's known
# pattern is a known failure: it is counted and listed, but it does not fail the job on its own.
function Get-Verdict([string]$Text, $Job) {
    $lines = @($Text -split "`r?`n")
    # Each PowerShell error record in a log carries one CategoryInfo and one FullyQualifiedErrorId line.
    $errors = @($lines | Where-Object { $_ -match '^\s*\+ (CategoryInfo|FullyQualifiedErrorId)' }).Count / 2
    # Case-sensitive: -match ignores case, so "RESULT: fails=0", the form the pane.ps1 jobs print,
    # would otherwise read as a FAIL. Both "RESULT: PASS" and "RESULT: fails=N" count.
    $result = $lines | Where-Object { $_ -cmatch '^\s*RESULT:\s*(PASS|FAIL|fails=\d+)' } | Select-Object -Last 1
    $fails = @($lines | Where-Object { $_ -cmatch '^\s*FAIL\b' -or ($Job.FailPattern -and $_ -match $Job.FailPattern) })
    $known = @($fails | Where-Object { $Job.KnownPattern -and $_ -match $Job.KnownPattern })
    $real = @($fails | Where-Object { -not ($Job.KnownPattern -and $_ -match $Job.KnownPattern) })
    $passes = @($lines | Where-Object { $_ -cmatch '^\s*PASS\b' -or ($Job.PassPattern -and $_ -match $Job.PassPattern) })
    $verdict = if ($result -and $result -cmatch 'PASS|fails=0\b') { 'PASS' }
               elseif ($result -and $real.Count) { 'FAIL' }
               elseif ($result -and $known.Count) { 'PASS' }
               elseif ($result) { 'FAIL' }
               elseif ($real.Count) { 'FAIL' } elseif ($passes.Count -or $known.Count) { 'PASS' } else { 'NO VERDICT' }
    # A job that stops on an error may already have printed PASS lines, so a pass with PowerShell
    # errors in its log is not a pass.
    if ($verdict -eq 'PASS' -and $errors -gt 0) { $verdict = 'ERRORS' }
    [pscustomobject]@{ Verdict = $verdict; Passes = $passes.Count; Fails = $real.Count; Known = $known.Count; Errors = [int][Math]::Ceiling($errors)
        FirstFail = $(if ($real.Count) { $real[0].Trim() } elseif ($known.Count) { 'known: ' + $known[0].Trim() } else { '' }) }
}

# The lines of a job's log that a runner repeats beside the verdict: the pointer was moved from outside,
# a job had to wait for the pane, or the Sandbox could not take the job's file at once. They explain a
# result and never change it.
function Get-RunNotes([string]$Text) {
    @($Text -split "`r?`n" | Where-Object { $_ -cmatch '^\s*NOTE  (the pointer was moved from outside|the job file was still in use|waited [\d.,]+ s more for the pane)' } | ForEach-Object { $_.Trim() })
}

function New-TimeoutVerdict([int]$Seconds) {
    [pscustomobject]@{ Verdict = 'TIMEOUT'; Passes = 0; Fails = 0; Known = 0; Errors = 0; FirstFail = "no result within $Seconds s" }
}

# Keeps a job's log as UTF-8. Windows PowerShell writes redirected output as UTF-16, and a plain search
# finds nothing in that. The log is opened for sharing, because a job that timed out may still hold it.
function Copy-LogAsUtf8([string]$From, [string]$To) {
    $stream = New-Object IO.FileStream($From, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]'ReadWrite, Delete'))
    try { $text = (New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8, $true)).ReadToEnd() } finally { $stream.Dispose() }
    Set-Content $To $text -Encoding UTF8 -NoNewline
}

# The kit saves the app's logs in <exchange>\out\app-logs-latest just before it deletes the app's data
# (kit\world.ps1, Save-AppLogs). That happens in the reset before the next job, so the logs there always
# belong to the job that just ended.
function Clear-LatestAppLogs([string]$OutIo) {
    $latest = Join-Path $OutIo 'app-logs-latest'
    if (Test-Path $latest) { Remove-Item $latest -Recurse -Force -ErrorAction SilentlyContinue }
}

# Says why the logs of a job are lost, or '' when they can be kept. $Step is what ran: the job itself, the
# reset after it, or the save after the last job. Only a timeout loses them, and only in the Sandbox,
# which is restarted after one. A hosted runner stays the same machine, so the next reset still finds them.
function Get-AppLogLoss([ValidateSet('job', 'reset', 'save')][string]$Step, [bool]$TimedOut, [bool]$Restarts) {
    if (-not ($TimedOut -and $Restarts)) { return '' }
    switch ($Step) {
        'job' { return 'it timed out, and the Sandbox was restarted' }
        'reset' { return 'the reset after it timed out' }
        'save' { return 'saving it timed out' }
    }
}

# Moves those logs to <run>\app-logs\<tag>, where the tag names the job that ended. $Lost says why the
# logs cannot be that job's, such as a timeout that restarted the Sandbox. A job without logs gets one
# "no log collected" line and no folder. It never throws, because missing evidence must not end a run.
function Receive-AppLogs([string]$OutIo, [string]$RunDir, [string]$Tag, [string]$Lost) {
    $latest = Join-Path $OutIo 'app-logs-latest'
    $to = Join-Path $RunDir "app-logs\$Tag"
    if (-not $Lost -and (Test-Path (Join-Path $latest 'old-logs.txt'))) { $Lost = 'the kit could not delete the logs of an earlier job' }
    if (-not $Lost -and -not (Test-Path (Join-Path $latest 'debug.log'))) { $Lost = 'the kit saved none' }
    if (-not $Lost) {
        try {
            # Copied and then deleted, not moved: a hosted runner keeps the two folders on different drives.
            New-Item -ItemType Directory -Force (Split-Path $to -Parent) | Out-Null
            Copy-Item $latest $to -Recurse -Force -ErrorAction Stop
        } catch {
            $Lost = $_.Exception.Message
            if (Test-Path $to) { Remove-Item $to -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    Clear-LatestAppLogs $OutIo
    if ($Lost) { "  no log collected for ${Tag}: $Lost" }
}

# The start of the SHA-256 of a build, which tells two builds of one version apart.
function Get-BuildHash([string]$Exe) { (Get-FileHash $Exe -Algorithm SHA256).Hash.Substring(0, 12) }

# The words a summary uses to name the build that was tested.
function Get-BuildNote([string]$Exe) {
    $info = Get-Item $Exe
    "``$($info.Name)``, file version $($info.VersionInfo.FileVersion), SHA-256 starts $(Get-BuildHash $Exe), written $($info.LastWriteTime.ToString('s'))"
}

# Returns the table of a summary as Markdown lines: one row per job.
function Format-SuiteTable($Rows) {
    '| Job | Verdict | Passes | Fails | Known | Errors | Seconds | First failure |'
    '|---|---|---|---|---|---|---|---|'
    foreach ($row in $Rows) { "| $($row.Job) | $($row.Verdict) | $($row.Passes) | $($row.Fails) | $($row.Known) | $($row.Errors) | $($row.Seconds) | $($row.FirstFail -replace '\|', '/') |" }
}

# Returns the summary as Markdown lines: a header that names the build, then the table.
function Format-SuiteSummary([string]$Title, [string]$Exe, [string]$Label, [double]$Minutes, [string]$Overall, $Rows) {
    $md = @("# $Title", '',
        "- Build: $(Get-BuildNote $Exe).",
        "- Label: $(if ($Label) { $Label } else { 'none' }). Took $Minutes minutes.",
        "- Verdict: **$Overall**.", '')
    return $md + @(Format-SuiteTable $Rows)
}

function Get-SuiteOverall($Rows) {
    $bad = @($Rows | Where-Object { $_.Verdict -ne 'PASS' })
    if ($bad.Count) { "FAIL ($($bad.Count) of $(@($Rows).Count) jobs)" } else { "PASS ($(@($Rows).Count) jobs)" }
}
