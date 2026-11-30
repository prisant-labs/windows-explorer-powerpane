# Closes the PowerPane demo Sandbox. Everything inside it is discarded. Screenshots already written to
# tests\ui\out\stage\io\out stay, and the next start.ps1 moves them to tests\ui\out\shots\.
# A shutdown inside the Sandbox leaves its window open on some Windows builds, so close the client.
# Close only a Sandbox you started: only one can run at a time, and another person or session may own it.
$p = Get-Process WindowsSandboxRemoteSession -ErrorAction SilentlyContinue
if (-not $p) { 'No Sandbox is running.'; return }
Stop-Process -Id $p.Id
'Sandbox closed.'
