# Runs INSIDE Windows Sandbox. The result contract for suite jobs written for run-suite.ps1: each check
# prints "PASS  <what>" or "FAIL  <what>", and the job ends with exactly one "RESULT: PASS" or
# "RESULT: FAIL <count>" line. run-suite.ps1 reads those lines; a job that never prints RESULT counts
# as failed, which is how a job that stops on an error is caught.
. C:\PowerPaneKit\helpers.ps1
$script:SuiteFails = 0
$script:SuiteChecks = 0
function Check([string]$What, [bool]$Ok, [string]$Detail) {
    $script:SuiteChecks++
    $state = 'PASS'; if (-not $Ok) { $state = 'FAIL'; $script:SuiteFails++ }
    if ($Detail) { '{0}  {1}  ({2})' -f $state, $What, $Detail } else { '{0}  {1}' -f $state, $What }
}
function Write-Result {
    if ($script:SuiteChecks -eq 0) { 'RESULT: FAIL 1 (no checks ran)'; return }
    if ($script:SuiteFails -eq 0) { 'RESULT: PASS' } else { "RESULT: FAIL $($script:SuiteFails)" }
}
