# Runs one job script inside the running PowerPane demo Sandbox and waits for it to finish. The job
# runs under Windows PowerShell 5.1 inside the Sandbox, and can dot-source C:\PowerPaneKit\helpers.ps1
# for Save-Screen, Invoke-ClickName, Send-ExplorerKeys, Close-Menu and the rest.
#
# Usage:  pwsh -File tests\ui\sandbox\job.ps1 -Name tabs -File tests\ui\jobs\tabs.ps1 -TimeoutSec 150
#         pwsh -File tests\ui\sandbox\job.ps1 -Name quick -Command ". C:\PowerPaneKit\helpers.ps1; Save-Screen quick"
# Start the Sandbox first with start.ps1, and close it with stop.ps1.
param([Parameter(Mandatory)][string]$Name, [string]$File, [string]$Command, [int]$TimeoutSec = 90)
$ErrorActionPreference = 'Stop'
$io = Join-Path (Split-Path $PSScriptRoot -Parent) 'out\stage\io'
$inbox = Join-Path $io 'inbox'
$out = Join-Path $io 'out'
if (-not (Test-Path (Join-Path $out 'ready.txt'))) { throw 'No ready Sandbox. Run start.ps1 first.' }

$dest = Join-Path $inbox "$Name.ps1"
if ($File) { Copy-Item $File $dest }
elseif ($Command) { Set-Content $dest $Command -Encoding UTF8 }
else { throw 'Pass -File or -Command.' }

$done = Join-Path $out "$Name.done"
Remove-Item $done -ErrorAction SilentlyContinue
$submitted = Get-Date
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while (-not (Test-Path $done) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (-not (Test-Path $done)) { throw "Job '$Name' did not finish within $TimeoutSec s." }
$log = Join-Path $out "$Name.log"
if (Test-Path $log) { Get-Content $log }
Get-ChildItem $out -Filter *.png | Where-Object { $_.LastWriteTime -ge $submitted.AddSeconds(-2) } |
    Sort-Object LastWriteTime | ForEach-Object { "png: $($_.FullName)" }
