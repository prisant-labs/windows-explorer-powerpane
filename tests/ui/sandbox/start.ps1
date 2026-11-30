# Starts a disposable Windows Sandbox that runs PowerPane against invented demo folders, so nothing
# the tests do can reach the developer's own files, pins or Explorer windows.
#
# Usage:  pwsh -File tests\ui\sandbox\start.ps1 -Dev        # the build in PowerPane\bin\x64\Release
#         pwsh -File tests\ui\sandbox\start.ps1 -Exe <path to PowerPane.exe>
#
# Then run jobs with job.ps1, and close the Sandbox with stop.ps1. Closing the Sandbox window
# discards everything inside it. Needs Windows 10 or 11 Pro or Enterprise with the Windows Sandbox
# feature turned on. Only one Sandbox can run at a time.
#
# The app's name comes from the staged exe's file name, so an older QuickPane.exe passed with -Exe
# still gets its own %APPDATA%\QuickPane folder and runs as QuickPane.
param([string]$Exe, [switch]$Dev, [switch]$Network, [int]$TimeoutSec = 240)
$ErrorActionPreference = 'Stop'

$ui = Split-Path $PSScriptRoot -Parent
$repo = Split-Path (Split-Path $ui -Parent) -Parent
if ($Dev) { $Exe = Join-Path $repo 'PowerPane\bin\x64\Release\PowerPane.exe' }
if (-not $Exe) { throw 'Pass -Dev, or -Exe with the path to a PowerPane.exe.' }
if (-not (Test-Path $Exe)) { throw "The app exe was not found at $Exe. Build it first with scripts\build.ps1." }
$app = [IO.Path]::GetFileNameWithoutExtension($Exe)
if (Get-Process WindowsSandbox, WindowsSandboxClient, WindowsSandboxRemoteSession -ErrorAction SilentlyContinue) {
    throw 'A Windows Sandbox is already running. Close it first; only one can run at a time.'
}

# Stage: the read-only kit (scripts and the app) and the writable exchange folder (inbox, out, lib).
# Everything lives under tests\ui\out, which git ignores.
$work = Join-Path $ui 'out\stage'
$kit = Join-Path $work 'kit'
$io = Join-Path $work 'io'
# Keep the previous run's screenshots: move them to tests\ui\out\shots\<timestamp> before the reset.
$old = Get-ChildItem (Join-Path $io 'out') -Filter *.png -ErrorAction SilentlyContinue
if ($old) {
    $keep = Join-Path $ui ('out\shots\' + (Get-Date -Format 'yyyy-MM-dd-HHmmss'))
    New-Item -ItemType Directory -Force $keep | Out-Null
    $old | Move-Item -Destination $keep
    "Kept $($old.Count) screenshot(s) from the last run in $keep"
}
if (Test-Path $kit) { Remove-Item $kit -Recurse -Force }
if (Test-Path $io) { Remove-Item $io -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $kit 'app'), (Join-Path $io 'inbox'), (Join-Path $io 'out'), (Join-Path $io 'lib') | Out-Null
Copy-Item (Join-Path $ui 'kit\*.ps1') $kit
# Several jobs dot-source C:\PowerPaneIO\lib\<name>.ps1.
Copy-Item (Join-Path $ui 'lib\*.ps1') (Join-Path $io 'lib')
Copy-Item $Exe (Join-Path $kit 'app')
if (Test-Path "$Exe.config") { Copy-Item "$Exe.config" (Join-Path $kit 'app') }
Set-Content (Join-Path $kit 'app-name.txt') $app -Encoding ASCII
"Staged $Exe ($((Get-Item $Exe).VersionInfo.FileVersion))"

# Networking is off unless -Network is passed, so the update check cannot run and nothing leaves the
# Sandbox. The clipboard is not shared, so a copy-path check cannot read or change the host's clipboard.
$wsb = Join-Path $work 'PowerPane-demo.wsb'
@"
<Configuration>
  <Networking>$(if ($Network) { "Enable" } else { "Disable" })</Networking>
  <MemoryInMB>4096</MemoryInMB>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$kit</HostFolder>
      <SandboxFolder>C:\PowerPaneKit</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$io</HostFolder>
      <SandboxFolder>C:\PowerPaneIO</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File C:\PowerPaneKit\inside.ps1</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content $wsb -Encoding UTF8

Start-Process $wsb
"Sandbox starting. Waiting up to $TimeoutSec s for the demo to be ready..."
$ready = Join-Path $io 'out\ready.txt'
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while (-not (Test-Path $ready) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
if (Test-Path $ready) { Get-Content $ready; "Output folder: $(Join-Path $io 'out')" }
else { throw "The Sandbox did not report ready within $TimeoutSec s. See $(Join-Path $io 'out\inside.log') if it exists." }
