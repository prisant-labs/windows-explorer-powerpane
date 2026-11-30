# Sandbox job: the two Select Folder fixes, and that Save As still works.
#  - A Select Folder dialog keeps its width across five opens with an inside pane (it grew one pane
#    width per open before).
#  - Clicking a pin in a Select Folder dialog opens that folder and leaves the dialog open (it chose the
#    folder and closed before).
#  - Save As: a pin click still navigates, the dialog stays open, and its width holds across opens.
. C:\PowerPaneKit\helpers.ps1
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace QpVf -Name U -MemberDefinition @'
public delegate bool EnumProc(IntPtr h, IntPtr l);
[DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
'@
$script:fails = 0
function Check([string]$Name, [bool]$Ok, [string]$Detail) {
  $state = 'FAIL'; if ($Ok) { $state = 'PASS' } else { $script:fails++ }
  "$state  $Name  ($Detail)"
}
$picker = Join-Path $env:TEMP 'pick-folder.ps1'
@'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
[ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFileDialogMin {
  [PreserveSig] int Show(IntPtr hwnd);
  void SetFileTypes(uint c, IntPtr f);
  void SetFileTypeIndex(uint i);
  void GetFileTypeIndex(out uint i);
  void Advise(IntPtr p, out uint c);
  void Unadvise(uint c);
  void SetOptions(uint o);
  void GetOptions(out uint o);
}
[ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] public class FileOpenDialogCls {}
public static class Picker {
  public static void Run() {
    var d = (IFileDialogMin)new FileOpenDialogCls();
    uint o; d.GetOptions(out o); d.SetOptions(o | 0x20 | 0x40);
    d.Show(IntPtr.Zero);
  }
}
"@
[Picker]::Run()
'@ | Set-Content $picker -Encoding UTF8

function Get-WinClass([IntPtr]$h) { $s = New-Object System.Text.StringBuilder 256; [void][QpVf.U]::GetClassName($h, $s, 256); $s.ToString() }
function Get-WinText([IntPtr]$h) { $s = New-Object System.Text.StringBuilder 512; [void][QpVf.U]::GetWindowText($h, $s, 512); $s.ToString() }
function Address([IntPtr]$d) {
  $script:addr = ''
  $cb = [QpVf.U+EnumProc]{ param($h, $l) $t = Get-WinText $h; if ((Get-WinClass $h) -eq 'ToolbarWindow32' -and $t -like 'Address:*') { $script:addr = $t.Substring(9).Trim(); return $false }; $true }
  [void][QpVf.U]::EnumChildWindows($d, $cb, [IntPtr]::Zero)
  $script:addr
}
function Close-Dialogs { for ($i = 0; $i -lt 4 -and [QpIn]::FindVisibleByClass('#32770') -ne [IntPtr]::Zero; $i++) { Send-DialogKeys '{ESC}' } }
function Wait-Dialog { $deadline = (Get-Date).AddSeconds(15); while ([QpIn]::FindVisibleByClass('#32770') -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }; Start-Sleep 3; [QpIn]::FindVisibleByClass('#32770') }
function Open-Picker { Start-Process powershell.exe -ArgumentList '-NoProfile', '-STA', '-WindowStyle', 'Hidden', '-File', $picker | Out-Null; Wait-Dialog }
function Width([IntPtr]$d) { $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($d, [ref]$r); $r.R - $r.L }

# Explorer windows would show the same pin names, so close them; only the dialog's pane is clicked.
foreach ($w in @((New-Object -ComObject Shell.Application).Windows())) { try { $w.Quit() } catch {} }
Close-Dialogs

# 1. Width across opens.
$widths = @(); $kinds = @()
for ($i = 0; $i -lt 5; $i++) { $d = Open-Picker; $widths += (Width $d); $kinds += (Get-DialogPaneKind); Close-Dialogs; Start-Sleep 1 }
Check 'Select Folder keeps its width across five opens' (@($widths | Sort-Object -Unique).Count -eq 1) ($widths -join ', ')
Check 'Select Folder gets an inside pane every time' (@($kinds | Where-Object { $_ -ne 'inside' }).Count -eq 0) ($kinds -join ', ')

# 2. A pin click navigates and leaves the dialog open.
$d = Open-Picker
$before = Address $d
[void](Invoke-ClickName 'Apollo'); Start-Sleep 3
$open = [QpVf.U]::IsWindow($d) -and [QpIn]::IsWindowVisible($d)
$after = if ($open) { Address $d } else { '(dialog closed)' }
Check 'Select Folder stays open after a pin click' $open "address before '$before'"
Check 'Select Folder opened the pinned folder' ($after -like '*Apollo*') "address after '$after'"
if ($open) { Save-Screen 'select-folder-pin-navigated' | Out-Null }
Close-Dialogs; Start-Sleep 1

# 3. Save As still navigates, and keeps its width.
$sw = @()
for ($i = 0; $i -lt 3; $i++) { Open-SaveDialog; $d = [QpIn]::FindVisibleByClass('#32770'); $sw += (Width $d); if ($i -lt 2) { Close-Dialogs; Start-Sleep 1 } }
Check 'Save As keeps its width across three opens' (@($sw | Sort-Object -Unique).Count -eq 1) ($sw -join ', ')
$d = [QpIn]::FindVisibleByClass('#32770')
[void](Invoke-ClickName 'Apollo'); Start-Sleep 3
$open = [QpVf.U]::IsWindow($d) -and [QpIn]::IsWindowVisible($d)
$after = if ($open) { Address $d } else { '(dialog closed)' }
Check 'Save As navigates on a pin click and stays open' ($open -and $after -like '*Apollo*') "address after '$after'"
Close-Dialogs
"fails: $script:fails"
Get-PowerPaneDialogLog 12 | ForEach-Object { '  log: ' + $_.Substring([Math]::Max(0, $_.Length - 160)) }
