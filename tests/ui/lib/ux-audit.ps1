# Shared helpers first written for the 2026-11-18 UX audit; the theme-regress suite job uses them.
# Runs INSIDE Windows Sandbox under Windows PowerShell 5.1. sandbox\start.ps1 (or
# ci\run-on-runner.ps1) stages it in C:\PowerPaneIO\lib. Jobs dot-source C:\PowerPaneIO\lib\ux-audit.ps1.
. C:\PowerPaneKit\helpers.ps1

$AE = [System.Windows.Automation.AutomationElement]
$UxWalker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$UxInteractive = 'Button', 'CheckBox', 'ComboBox', 'Edit', 'Hyperlink', 'ListItem', 'TreeItem', 'TabItem', 'MenuItem', 'RadioButton', 'Slider'

if (-not ('QpUx' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpUx {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr w, string l, uint flags, uint timeout, out UIntPtr result);
    public static void BroadcastThemeChange() {
        UIntPtr r;
        SendMessageTimeout((IntPtr)0xFFFF, 0x001A, UIntPtr.Zero, "ImmersiveColorSet", 0x0002, 3000, out r);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct HIGHCONTRAST { public int cbSize; public int dwFlags; public string lpszDefaultScheme; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(int action, int param, ref HIGHCONTRAST hc, int winIni);
    public static bool SetHighContrast(bool on) {
        var hc = new HIGHCONTRAST { cbSize = Marshal.SizeOf(typeof(HIGHCONTRAST)), dwFlags = on ? 1 : 0, lpszDefaultScheme = null };
        return SystemParametersInfo(0x0043, hc.cbSize, ref hc, 3);
    }
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
"@
}

function Note([string]$Text) { "NOTE  $Text" }
function Check([string]$What, [bool]$Ok) { '{0}  {1}' -f $(if ($Ok) { 'PASS' } else { 'FAIL' }), $What }

function Get-AppIds { @(Get-Process $QpApp -ErrorAction SilentlyContinue | ForEach-Object { $_.Id }) }

function Get-TypeName($el) { $el.Current.ControlType.ProgrammaticName.Replace('ControlType.', '') }

# First element of the app's process with this exact name, optionally limited to some control types.
function Find-App([string]$Name, [string[]]$Types, [int]$TimeoutSec = 4) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($procId in Get-AppIds) {
            $cond = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition ($AE::NameProperty), $Name),
                (New-Object System.Windows.Automation.PropertyCondition ($AE::ProcessIdProperty), $procId))
            foreach ($el in $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
                if (-not $Types -or $Types -contains (Get-TypeName $el)) { return $el }
            }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

# First descendant of $Scope with this exact name, optionally limited to some control types.
function Find-In($Scope, [string]$Name, [string[]]$Types) {
    $cond = New-Object System.Windows.Automation.PropertyCondition ($AE::NameProperty), $Name
    foreach ($el in $Scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
        if (-not $Types -or $Types -contains (Get-TypeName $el)) { return $el }
    }
    return $null
}

function Click-El($El, [switch]$Right) {
    if (-not $El) { return $false }
    $r = $El.Current.BoundingRectangle
    Invoke-Click ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)) -Right:$Right
    return $true
}

# The pane's root element: walk up from the gear until the parent belongs to another process.
function Get-PaneRoot {
    $gear = Find-App 'Settings' @('Button') 8
    if (-not $gear) { return $null }
    $ids = Get-AppIds
    $cur = $gear
    while ($true) {
        $parent = $UxWalker.GetParent($cur)
        if (-not $parent -or -not ($ids -contains $parent.Current.ProcessId)) { return $cur }
        $cur = $parent
    }
}

# Every interactive element under $El as "type|name|automationId".
function Get-Controls($El) {
    $out = @()
    $child = $UxWalker.GetFirstChild($El)
    while ($child) {
        $t = Get-TypeName $child
        if ($t -ne 'ScrollBar' -and $t -ne 'TitleBar') {
            if ($UxInteractive -contains $t) { $out += ('{0}|{1}|{2}' -f $t, $child.Current.Name, $child.Current.AutomationId) }
            $out += Get-Controls $child
        }
        $child = $UxWalker.GetNextSibling($child)
    }
    return $out
}

# Controls whose name is empty, or is only an icon-font glyph (Private Use Area), which a screen
# reader reads as noise or skips.
function Get-BadNames([string[]]$Controls) {
    $Controls | Where-Object {
        $name = $_.Split('|')[1]
        [string]::IsNullOrWhiteSpace($name) -or $name -match '^[\uE000-\uF8FF\s]+$'
    }
}

function Dump-Tree($El, [int]$Depth, [int]$Max) {
    if ($Depth -gt $Max) { return }
    $c = $El.Current
    ('  ' * $Depth) + (Get-TypeName $El) + ' name="' + $c.Name + '" id="' + $c.AutomationId + '" focusable=' + $c.IsKeyboardFocusable
    $child = $UxWalker.GetFirstChild($El)
    while ($child) { Dump-Tree $child ($Depth + 1) $Max; $child = $UxWalker.GetNextSibling($child) }
}

function Get-FocusedName {
    $el = $AE::FocusedElement
    if (-not $el) { return '(none)' }
    $mine = (Get-AppIds) -contains $el.Current.ProcessId
    return ('{0}|{1}|{2}' -f (Get-TypeName $el), $el.Current.Name, $(if ($mine) { 'app' } else { 'other:' + $el.Current.ProcessId }))
}

function Send-Keys([string]$Keys) { [System.Windows.Forms.SendKeys]::SendWait($Keys); Start-Sleep -Milliseconds 450 }

$UxPersonalize = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize'
function Set-AppsDark([bool]$Dark) {
    Set-ItemProperty $UxPersonalize -Name AppsUseLightTheme -Value $(if ($Dark) { 0 } else { 1 }) -Type DWord
    Set-ItemProperty $UxPersonalize -Name SystemUsesLightTheme -Value $(if ($Dark) { 0 } else { 1 }) -Type DWord
    [QpUx]::BroadcastThemeChange(); Start-Sleep -Seconds 4
}
