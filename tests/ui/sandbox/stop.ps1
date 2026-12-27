# Closes the PowerPane demo Sandbox. Everything inside it is discarded. Screenshots already written to
# tests\ui\out\stage\io\out stay, and the next start.ps1 moves them to tests\ui\out\shots\.
# A shutdown inside the Sandbox leaves its window open on some Windows builds, so close the client.
# Close only a Sandbox you started: only one can run at a time, and another person or session may own it.
$p = Get-Process WindowsSandboxRemoteSession -ErrorAction SilentlyContinue
if (-not $p -and -not (Get-Process WindowsSandbox* -ErrorAction SilentlyContinue)) { 'No Sandbox is running.'; return }
# With no window, one is still closing or a start hung. Only wait for it, and never stop the rest.
if ($p) { Stop-Process -Id $p.Id }
# Closing takes Windows up to half a minute after the window goes. A Sandbox opened before that only
# shows "only one instance", and the caller then waits for a Sandbox that never starts. Every process
# named WindowsSandbox* counts, because WindowsSandboxServer outlives the window by 11 s or more.
$deadline = (Get-Date).AddSeconds(120)
while ((Get-Process WindowsSandbox* -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
$left = @(Get-Process WindowsSandbox* -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
if ($left) { "The Sandbox is still running after 120 s: $($left -join ', ')" } else { 'Sandbox closed.' }
