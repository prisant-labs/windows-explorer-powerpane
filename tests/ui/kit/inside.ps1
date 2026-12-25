# Runs INSIDE Windows Sandbox at logon (Windows PowerShell 5.1). It builds a fake world, starts
# PowerPane in it, and then runs jobs the host drops into C:\PowerPaneIO\inbox. Nothing here can see
# the host's files: the only shared folders are this read-only kit and the C:\PowerPaneIO exchange.
$ErrorActionPreference = 'Continue'
$io = 'C:\PowerPaneIO'
$out = Join-Path $io 'out'
$inbox = Join-Path $io 'inbox'
New-Item -ItemType Directory -Force $out, $inbox | Out-Null
Start-Transcript -Path (Join-Path $out 'inside.log') -Append | Out-Null

# 1 to 4. Demo folders with invented names, PowerPane groups, the app started from a writable local
# copy, and an Explorer window on the demo folders. world.ps1 holds the steps, so the suite runner's
# reset job can build the same world again between jobs. The app name comes from start.ps1, so an old
# QuickPane.exe gets its own data folder.
. C:\PowerPaneKit\world.ps1
New-DemoWorld
$app = $script:WorldApp

$info = "ready $(Get-Date -Format s)`r`n$app running: " + [bool](Get-Process $app -ErrorAction SilentlyContinue)
$info | Set-Content (Join-Path $out 'ready.txt')

# 5. Job loop. Each job is a .ps1 file; its output goes to out\<name>.log, then out\<name>.done appears.
# The host may still hold a file that has just appeared in the inbox, and the move then fails. Such a job
# stays in the inbox for the next pass, without a .done file. On 2026-12-25 the loop went on after a failed
# move and wrote .done for a job that had not run, so the suite recorded a failure 2 seconds after it sent
# the job, and the job then ran and passed too late to count. The job's own log says when this happened,
# because the suite keeps that log and repeats the note beside the verdict.
$waiting = @{}
while ($true) {
    foreach ($job in Get-ChildItem $inbox -Filter *.ps1 | Sort-Object Name) {
        $name = $job.BaseName
        $run = Join-Path $out "$name.ps1"
        try { Move-Item $job.FullName $run -Force -ErrorAction Stop }
        catch {
            if (-not $waiting[$name]) { $waiting[$name] = @{ Since = Get-Date; Why = $_.Exception.Message } }
            continue
        }
        $note = @()
        if ($waiting[$name]) {
            $late = [Math]::Round(((Get-Date) - $waiting[$name].Since).TotalSeconds, 1)
            $note = "NOTE  the job file was still in use, so the job started $late s late: $($waiting[$name].Why)"
            $waiting.Remove($name)
        }
        # Starts the log again even without a note, because a job sent twice uses the same name.
        $note > (Join-Path $out "$name.log")
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run *>> (Join-Path $out "$name.log")
        Get-Date -Format s | Set-Content (Join-Path $out "$name.done")
    }
    Start-Sleep -Milliseconds 500
}
