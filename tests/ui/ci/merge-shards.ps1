# The last job of the ui-smoke workflow, which carries the check named ui-smoke. It joins what the parts
# left and decides the run: every job of the workflow must have succeeded, and every job of ci.txt must
# have exactly one row, a pass. The decision is Get-ShardProblems in common\suite-list.ps1, which
# common\selftest.ps1 checks. This script only reads files and writes a summary. It starts no app and
# touches no desktop, so it is safe on any machine.
#
# Usage (from .github\workflows\ui-smoke.yml):
#   pwsh -File tests\ui\ci\merge-shards.ps1 -PartsDir <the parts' artifacts> -OutDir <folder> -BuildResult <result> -ShardResult <result>
# Exits 1 when anything keeps the run from passing.
param([Parameter(Mandatory)][string]$PartsDir, [Parameter(Mandatory)][string]$OutDir, [string]$List,
      [string]$BuildResult, [string]$ShardResult, [string]$StepSummary = $env:GITHUB_STEP_SUMMARY)
$ErrorActionPreference = 'Stop'
$ui = Split-Path $PSScriptRoot -Parent
. (Join-Path $ui 'common\suite-list.ps1')
. (Join-Path $ui 'common\app-log.ps1')
if (-not $List) { $List = Join-Path $ui 'ci.txt' }
$List = (Resolve-Path $List).Path
$jobs = Read-SuiteList $List (Split-Path $List -Parent) $null
New-Item -ItemType Directory -Force $OutDir | Out-Null

$parts = @(Read-SuiteParts $PartsDir)
$problems = @(Get-ShardProblems $jobs $parts $BuildResult $ShardResult)
# The parts are unbroken and in order, so their rows are in the order of the list.
$rows = @($parts | ForEach-Object { $_.Rows } | Where-Object { $_ })
$overall = if ($problems.Count) { "FAIL ($($problems.Count) problem(s))" } else { Get-SuiteOverall $rows }

$md = @('# UI smoke run on a GitHub-hosted runner', '')
if ($parts.Count) { $md += "- Build: $($parts[0].Build)." }
$md += @($parts | ForEach-Object { "- Part $($_.Shard) of $($_.Of): $(@($_.Rows).Count) job(s) in $($_.Minutes) minutes. $($_.Runner)" })
$md += "- Verdict: **$overall**."
if ($problems.Count) { $md += @('', '## Why it did not pass', '') + @($problems | ForEach-Object { "- $_" }) }
$md += @('') + @(Format-SuiteTable $rows)
$summary = Join-Path $OutDir 'summary.md'
$md | Set-Content $summary -Encoding UTF8
if ($StepSummary) { $md | Add-Content $StepSummary -Encoding UTF8 }
# A report only, added after the verdict above is settled. Each part's app logs came with its artifact.
Add-AppLogSummary { foreach ($part in $parts) { Read-AppLogs $part.Dir @($part.Rows | ForEach-Object { $_.Tag }) } } @($summary, $StepSummary)

$problems
"SUITE: $overall"
if ($problems.Count) { exit 1 } else { exit 0 }
