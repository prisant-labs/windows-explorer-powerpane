# Stops any kit or job script that is not running in Windows Sandbox or on a GitHub-hosted runner.
# The kit deletes PowerPane's data folders, stops every PowerPane process, closes every Explorer
# window and clicks and types into the desktop. On a developer's own desktop that would wipe their
# pins and settings, so helpers.ps1 and world.ps1 dot-source this file first, and every job
# dot-sources helpers.ps1. Windows PowerShell 5.1 syntax only.
#
# Windows Sandbox always signs in as WDAGUtilityAccount. GitHub sets GITHUB_ACTIONS=true on every
# runner and RUNNER_ENVIRONMENT=github-hosted only on the throwaway machines it provides; a
# self-hosted runner is a real computer, so it is refused too.
function Test-UiTestMachine {
    if ($env:USERNAME -eq 'WDAGUtilityAccount') { return $true }
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted') { return $true }
    return $false
}
if (-not (Test-UiTestMachine)) {
    throw ('The PowerPane UI test kit runs only inside Windows Sandbox or on a GitHub-hosted runner. ' +
           'It deletes PowerPane data and drives the desktop, so it refuses to run here. ' +
           'Use tests\ui\sandbox\run-suite.ps1, which starts a Sandbox for you.')
}
