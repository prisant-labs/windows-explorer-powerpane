# Builds the demo world once, for ci\run-on-runner.ps1. In the Sandbox, inside.ps1 does this at logon.
. C:\PowerPaneKit\world.ps1
New-DemoWorld
"world: built, $($script:WorldApp) running: " + [bool](Get-Process $script:WorldApp -ErrorAction SilentlyContinue)
