# Checks the rules in common\ that both runners trust, on sample text: how a suite list is read and how
# a job's log is scored. It starts no app, loads nothing from kit\, and never looks at the desktop, so
# it is safe on any machine. It writes only to its own folder under the system temp folder.
#
# run-suite.ps1 and the UI workflows call it first, so a broken rule stops a run in a second instead of
# after half an hour. It is not part of build-and-test, which gets no UI step.
#   pwsh -File tests\ui\common\selftest.ps1
# Exits 1 and lists every case that failed.
param()
$ErrorActionPreference = 'Stop'
$ui = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'suite-list.ps1')

$script:Cases = 0
$script:Misses = New-Object System.Collections.Generic.List[string]
function Test-Case([string]$What, [bool]$Ok, [string]$Detail) {
    $script:Cases++
    if (-not $Ok) { $script:Misses.Add($(if ($Detail) { "$What ($Detail)" } else { $What })) }
}
# The message an action throws, or '' when it does not throw.
function Get-Thrown([scriptblock]$Action) {
    try { & $Action | Out-Null; return '' } catch { return $_.Exception.Message }
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('ui-selftest-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force (Join-Path $temp 'jobs') | Out-Null
    foreach ($name in 'tabs', 'settings', 'edges', 'style') { Set-Content (Join-Path $temp "jobs\$name.ps1") '# sample' }
    $sampleCi = Join-Path $temp 'ci.txt'
    $sampleSuite = Join-Path $temp 'suite.txt'
    Set-Content $sampleCi @(
        '# a note', '',
        'tabs     | jobs\tabs.ps1     | 150',
        'settings | jobs\settings.ps1 | 360 | - | - | slow .+ \(measured \d+ ms\)')
    Set-Content $sampleSuite @(
        'tabs     | jobs\tabs.ps1     | 150 | BROKEN|LOST | ^same\s',
        'settings | jobs\settings.ps1 | 360',
        'edges    | jobs\edges.ps1    | 400 | - | - | left edge: one sample',
        'style    | jobs\style.ps1    | 200')

    # The list reader.
    $all = Read-SuiteList $sampleCi $temp $null
    Test-Case 'a list without -Only gives every job in order' (($all.Name -join ',') -eq 'tabs,settings') ($all.Name -join ',')
    Test-Case 'a "-" column is empty and the known pattern is read' ($all[1].FailPattern -eq '' -and $all[1].KnownPattern -like 'slow*')
    $first = @(Read-SuiteList $sampleSuite $temp $null)[0]
    Test-Case 'a pattern keeps its own "|"' ($first.FailPattern -eq 'BROKEN|LOST' -and $first.PassPattern -eq '^same\s') $first.FailPattern
    $some = @(Read-SuiteList $sampleSuite $temp @('style, tabs'))
    Test-Case '-Only takes one comma list and keeps the order of the suite list' (($some.Name -join ',') -eq 'tabs,style') ($some.Name -join ',')
    $thrown = Get-Thrown { Read-SuiteList $sampleSuite $temp @('tabs,typo') }
    Test-Case 'an unknown job name beside a known one stops the run and is named' ($thrown -like '*typo*') "threw '$thrown'"
    $thrown = Get-Thrown { Read-SuiteList $sampleSuite $temp @('typo') }
    Test-Case 'an unknown job name alone stops the run and is named' ($thrown -like '*typo*') "threw '$thrown'"
    Test-Case 'an -Only that names nothing stops the run' ((Get-Thrown { Read-SuiteList $sampleSuite $temp @(' , ') }) -ne '')
    foreach ($list in 'suite.txt', 'ci.txt') {
        $thrown = Get-Thrown { Read-SuiteList (Join-Path $ui $list) $ui $null }
        Test-Case "$list can be read" ($thrown -eq '') $thrown
    }

    # The verdict rules.
    $plain = [pscustomobject]@{ FailPattern = ''; PassPattern = ''; KnownPattern = '' }
    $known = [pscustomobject]@{ FailPattern = ''; PassPattern = ''; KnownPattern = 'one sample' }
    $dialog = [pscustomobject]@{ FailPattern = 'DRIFT'; PassPattern = '^same '; KnownPattern = '' }
    $errorRecord = "    + CategoryInfo          : NotSpecified`r`n    + FullyQualifiedErrorId : Sample"
    foreach ($c in @(
        @('RESULT: PASS passes',                   $plain,  "PASS  a`r`nRESULT: PASS", 'PASS'),
        @('RESULT: fails=0 passes',                $plain,  "PASS  a`r`nRESULT: fails=0", 'PASS'),
        @('RESULT: fails=2 fails',                 $plain,  "PASS  a`r`nRESULT: fails=2", 'FAIL'),
        @('a FAIL line fails',                     $plain,  "PASS  a`r`nFAIL  b", 'FAIL'),
        @('only a known failure passes',           $known,  "PASS  a`r`nFAIL  one sample`r`nRESULT: FAIL 1", 'PASS'),
        @('a known failure beside a real one fails', $known, "FAIL  one sample`r`nFAIL  b`r`nRESULT: FAIL 2", 'FAIL'),
        @('a known failure fails without its pattern', $plain, "PASS  a`r`nFAIL  one sample`r`nRESULT: FAIL 1", 'FAIL'),
        @('a fail pattern fails',                  $dialog, "same a`r`nDRIFT 4 px", 'FAIL'),
        @('a pass pattern passes',                 $dialog, 'same a', 'PASS'),
        @('a pass with error records is ERRORS',   $plain,  "PASS  a`r`n$errorRecord`r`nRESULT: PASS", 'ERRORS'),
        @('a log with no result is NO VERDICT',    $plain,  'hello', 'NO VERDICT'))) {
        $v = Get-Verdict $c[2] $c[1]
        Test-Case "verdict: $($c[0])" ($v.Verdict -eq $c[3]) "read $($v.Verdict)"
    }
    $rows = @([pscustomobject]@{ Verdict = 'PASS' }, [pscustomobject]@{ Verdict = 'TIMEOUT' })
    Test-Case 'a timeout fails the suite' ((Get-SuiteOverall $rows) -eq 'FAIL (1 of 2 jobs)') (Get-SuiteOverall $rows)
    Test-Case 'all passes pass the suite' ((Get-SuiteOverall @($rows[0])) -eq 'PASS (1 jobs)') (Get-SuiteOverall @($rows[0]))
}
finally {
    if (Test-Path $temp) { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($script:Misses.Count) {
    "selftest: $($script:Misses.Count) of $($script:Cases) cases failed"
    $script:Misses | ForEach-Object { "  $_" }
    exit 1
}
"selftest: $($script:Cases) cases passed"
exit 0
