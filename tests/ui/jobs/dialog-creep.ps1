# Suite job: a Save dialog with the inside pane must not reopen wider each time
# (prisant-labs/windows-explorer-powerpane#103). Opens and closes the same dialog four times without
# touching it. Every open must have the inside pane, and the settled outer width must stay the same.
# Built from the earlier untracked job dialog-creep-probe.ps1, with checks in place of printed widths.
. C:\PowerPaneKit\suite-lib.ps1
if (-not ('QpCreep' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class QpCreep {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public static int Width(IntPtr h) { RECT r; return GetWindowRect(h, out r) ? r.R - r.L : -1; }
}
"@
}
Close-Menu
$widths = @(); $kinds = @()
for ($i = 1; $i -le 4; $i++) {
    Open-SaveDialog
    Start-Sleep -Milliseconds 1500
    $dlg = [QpIn]::FindVisibleByClass('#32770')
    $widths += [QpCreep]::Width($dlg); $kinds += (Get-DialogPaneKind)
    "open {0}: width={1} pane={2}" -f $i, $widths[-1], $kinds[-1]
    Send-DialogKeys '{ESC}'
    Start-Sleep -Seconds 1
}
Check 'every open has the inside pane' (@($kinds | Where-Object { $_ -ne 'inside' }).Count -eq 0) ($kinds -join ',')
$spread = ($widths | Measure-Object -Maximum).Maximum - ($widths | Measure-Object -Minimum).Minimum
Check 'the width holds across four opens' ($widths[0] -gt 0 -and $spread -le 2) ($widths -join '/')
'--- PowerPane dialog log:'
Get-PowerPaneDialogLog 8
Write-Result
