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
while ($true) {
    foreach ($job in Get-ChildItem $inbox -Filter *.ps1 | Sort-Object Name) {
        $name = $job.BaseName
        $run = Join-Path $out "$name.ps1"
        Move-Item $job.FullName $run -Force
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run *> (Join-Path $out "$name.log")
        Get-Date -Format s | Set-Content (Join-Path $out "$name.done")
    }
    Start-Sleep -Milliseconds 500
}
