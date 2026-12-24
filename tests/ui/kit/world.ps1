# Runs INSIDE Windows Sandbox (Windows PowerShell 5.1). Builds the demo world PowerPane runs in:
# invented folders, PowerPane groups, the running app, and one Explorer window. inside.ps1 calls
# New-DemoWorld once at logon. The suite runner's reset job (reset-world.ps1) calls Reset-DemoWorld
# between jobs, so each suite job starts from the same state. Nothing here can see the host's files.
# On a GitHub-hosted runner, ci\run-on-runner.ps1 stages the same C:\PowerPaneKit folder and calls
# build-world.ps1 and reset-world.ps1 directly. guard.ps1 throws on any other machine, because
# Reset-DemoWorld deletes PowerPane's data folders.
. (Join-Path $PSScriptRoot 'guard.ps1')
. (Join-Path $PSScriptRoot 'wait-pane.ps1')

$script:WorldApp = 'PowerPane'
if (Test-Path 'C:\PowerPaneKit\app-name.txt') { $script:WorldApp = (Get-Content 'C:\PowerPaneKit\app-name.txt' -TotalCount 1).Trim() }
$script:WorldDemo = 'C:\Demo'
# The theme the Sandbox started with, saved at the first build so a reset can put it back after a job
# that switches dark mode or high contrast.
$script:WorldState = 'C:\PowerPaneWorld'
$script:WorldPersonalize = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'

function New-DemoFolders {
    $folders = 'Projects\Apollo', 'Projects\Borealis', 'Projects\Cascade', 'Clients\Contoso', 'Clients\Fabrikam',
               'Clients\Northwind', 'Reference\Manuals', 'Reference\Templates', 'Archive\2025', 'Archive\2024'
    foreach ($f in $folders) { New-Item -ItemType Directory -Force (Join-Path $script:WorldDemo $f) | Out-Null }
    foreach ($f in 'Projects\Apollo', 'Projects\Borealis', 'Clients\Contoso') {
        'Demo notes' | Set-Content (Join-Path $script:WorldDemo "$f\notes.txt")
        'Demo plan' | Set-Content (Join-Path $script:WorldDemo "$f\plan.md")
    }
}

# PowerPane groups, in the on-disk layout GroupStore reads: Groups\NN_Group\TT_Tab\NNN_Name.lnk.
# "Work" has two tabs, so the multi-tab menus can be exercised. "Reference" has one tab.
function New-DemoGroups {
    $demo = $script:WorldDemo
    $groups = Join-Path $env:APPDATA "$($script:WorldApp)\Groups"
    $shell = New-Object -ComObject WScript.Shell
    $pins = @(
        @("01_Work\01_Projects", 1, "$demo\Projects\Apollo"),
        @("01_Work\01_Projects", 2, "$demo\Projects\Borealis"),
        @("01_Work\01_Projects", 3, "$demo\Projects\Cascade"),
        @("01_Work\02_Clients", 1, "$demo\Clients\Contoso"),
        @("01_Work\02_Clients", 2, "$demo\Clients\Fabrikam"),
        @("02_Reference\01_Docs", 1, "$demo\Reference\Manuals"),
        @("02_Reference\01_Docs", 2, "$demo\Reference\Templates"),
        @("02_Reference\01_Docs", 3, "$demo\Projects\Apollo\notes.txt"))
    foreach ($p in $pins) {
        $tabDir = Join-Path $groups $p[0]
        New-Item -ItemType Directory -Force $tabDir | Out-Null
        $leaf = Split-Path $p[2] -Leaf
        $lnk = $shell.CreateShortcut((Join-Path $tabDir ('{0:000}_{1}.lnk' -f $p[1], $leaf)))
        $lnk.TargetPath = $p[2]
        $lnk.Save()
    }
}

function Start-DemoApp {
    $app = $script:WorldApp
    New-Item -ItemType Directory -Force "C:\$app" | Out-Null
    Copy-Item 'C:\PowerPaneKit\app\*' "C:\$app\" -Force
    Start-Process "C:\$app\$app.exe"
    Start-Sleep -Seconds 6
}

function Open-DemoExplorer {
    Start-Process explorer.exe 'C:\Demo\Projects'
    Start-Sleep -Seconds 5
}

function Save-WorldTheme {
    New-Item -ItemType Directory -Force $script:WorldState | Out-Null
    $p = Get-ItemProperty $script:WorldPersonalize -ErrorAction SilentlyContinue
    "$($p.AppsUseLightTheme),$($p.SystemUsesLightTheme)" | Set-Content (Join-Path $script:WorldState 'theme.txt')
}

function New-DemoWorld {
    New-DemoFolders
    New-DemoGroups
    Save-WorldTheme
    Start-DemoApp
    Open-DemoExplorer
}

# Closes the app with --exit, as a person would, and waits for it and its watchdog, so its log holds the
# shutdown lines. Returns a line only when it had to stop the app.
function Stop-DemoApp {
    $app = $script:WorldApp
    $exe = "C:\$app\$app.exe"
    if (Get-Process $app -ErrorAction SilentlyContinue) {
        if (Test-Path $exe) { Start-Process $exe -ArgumentList '--exit' -Wait }
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Process $app -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    }
    $left = @(Get-Process $app -ErrorAction SilentlyContinue)
    if ($left.Count) { $left | Stop-Process -Force; "reset: $app did not exit within 20 s and was stopped" }
}

# Copies the app's logs to the exchange folder, where the runner on the other side picks them up for the
# job that just ended (common\suite-list.ps1, Receive-AppLogs). The old copy goes first, so a job whose
# logs are missing never gets the logs of the job before it. When a file of the old copy cannot be
# deleted, because another program holds it open, old-logs.txt tells the runner to take none. The logs
# hold only the demo world's paths, and guard.ps1 above keeps this off any real desktop.
function Save-AppLogs {
    $latest = 'C:\PowerPaneIO\out\app-logs-latest'
    if (Test-Path $latest) { Remove-Item $latest -Recurse -Force -ErrorAction SilentlyContinue }
    if (@(Get-ChildItem $latest -Recurse -File -Force -ErrorAction SilentlyContinue).Count) {
        'could not be deleted' | Set-Content (Join-Path $latest 'old-logs.txt')
        "app logs: not saved, because the old copy at $latest could not be deleted"
        return
    }
    $logs = Join-Path $env:APPDATA "$($script:WorldApp)\Logs"
    if (-not (Test-Path $logs)) { "app logs: none at $logs"; return }
    # The contents, not the folder: Copy-Item puts a folder inside a target that still exists.
    New-Item -ItemType Directory -Force $latest | Out-Null
    Copy-Item (Join-Path $logs '*') $latest -Recurse -Force
    "app logs: saved $(@(Get-ChildItem $latest -File).Count) file(s)"
}

# Puts the Sandbox back to the state New-DemoWorld left it in, without restarting the Sandbox:
# stops the app, saves its logs, closes Explorer windows, file dialogs and helper windows a job left
# open, puts the theme back, deletes the app's data, and builds the world again. Returns one line per
# step.
function Reset-DemoWorld {
    $app = $script:WorldApp
    Stop-DemoApp
    # A job may also have started another build, such as an old control copy.
    Get-Process PowerPane, QuickPane -ErrorAction SilentlyContinue | Stop-Process -Force
    # Between the exit above and the delete below, so the log has its last lines and is still there.
    Save-AppLogs

    # File dialogs come from helper PowerShell hosts the jobs start; other windows from small tools.
    $self = $PID
    Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" | Where-Object {
        $_.ProcessId -ne $self -and $_.CommandLine -match 'FileDialog|FolderBrowserDialog|ShowDialog'
    } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-Process notepad, charmap, mspaint -ErrorAction SilentlyContinue | Stop-Process -Force

    $shellApp = New-Object -ComObject Shell.Application
    foreach ($w in @($shellApp.Windows())) { try { $w.Quit() } catch { } }
    Start-Sleep -Seconds 2
    # hung-window leaves a window that no number of Quit calls closed, on any build. Three of them met
    # click-actions, which read the folder of the wrong one (run 51246168351). Closing by handle worked.
    if (-not ('WorldWin' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class WorldWin {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    public static IntPtr[] Folders() {
        var list = new List<IntPtr>();
        for (var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "CabinetWClass", null); h != IntPtr.Zero; h = FindWindowEx(IntPtr.Zero, h, "CabinetWClass", null)) list.Add(h);
        return list.ToArray();
    }
    public static void Close(IntPtr h) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }
}
'@
    }
    $asked = @{}
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt 8000) {
        $open = @([WorldWin]::Folders())
        if (-not $open.Count) { break }
        foreach ($h in $open) { if (-not $asked["$h"]) { $asked["$h"] = $true; [WorldWin]::Close($h) } }
        Start-Sleep -Milliseconds 100
    }
    # The runners print this line when a window is still open, because the next job then starts wrong.
    if ($asked.Count) { "reset: asked $($asked.Count) folder window(s) to close by handle, $(@([WorldWin]::Folders()).Count) still open" }
    # A pointer that the last job left on the pane's gear opened its tooltip when the new pane appeared under
    # it. The tooltip covered the gear, and profile-row's click on it was lost.
    Add-Type -AssemblyName System.Windows.Forms
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($screen.Left + $screen.Width * 0.7)), ([int]($screen.Top + $screen.Height * 0.7))
    if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe; Start-Sleep -Seconds 5; 'reset: restarted the Explorer shell' }

    $theme = Join-Path $script:WorldState 'theme.txt'
    if (Test-Path $theme) {
        $v = (Get-Content $theme -TotalCount 1).Split(',')
        foreach ($pair in @(@('AppsUseLightTheme', $v[0]), @('SystemUsesLightTheme', $v[1]))) {
            if ($pair[1] -ne '') { Set-ItemProperty $script:WorldPersonalize -Name $pair[0] -Value ([int]$pair[1]) -Type DWord }
        }
    }

    # File dialogs remember their last size here. A job that sized one narrow would otherwise change
    # which attach path the next job's dialog takes.
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\CIDSizeMRU' -Recurse -Force -ErrorAction SilentlyContinue

    Remove-Item (Join-Path $env:APPDATA $app) -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:LOCALAPPDATA $app) -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $script:WorldDemo -Recurse -Force -ErrorAction SilentlyContinue
    New-DemoFolders
    New-DemoGroups
    Start-DemoApp
    Open-DemoExplorer
    Wait-PaneShown 'Settings' 40
    "reset: done, $app running: " + [bool](Get-Process $app -ErrorAction SilentlyContinue)
}
