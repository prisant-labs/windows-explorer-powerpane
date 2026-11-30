# Sandbox job: the dialog matrix. For each kind of file dialog and each File dialogs setting, records
# the pane kind on three opens, whether the width holds across them, and whether clicking a pin opens
# that folder with the dialog still open. Run it in a fresh Sandbox, so dialogs start at their default
# size. Explorer windows are closed first, so the only pane with the pin is the dialog's.
. C:\PowerPaneKit\helpers.ps1
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace QpMx -Name U -MemberDefinition @'
public delegate bool EnumProc(IntPtr h, IntPtr l);
[DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
[DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
'@
$exe = "C:\$QpApp\$QpApp.exe"
$settingsPath = Join-Path $env:APPDATA "$QpApp\settings.json"
$tmp = $env:TEMP

# One small script per dialog kind, each run in its own process so the dialog has its own owner.
$scripts = [ordered]@{
  'Open'          = 'Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.OpenFileDialog; $d.InitialDirectory = ''C:\Demo''; $d.Filter = ''Text files|*.txt|All files|*.*''; [void]$d.ShowDialog()'
  'Save As'       = 'Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.SaveFileDialog; $d.InitialDirectory = ''C:\Demo''; $d.FileName = ''report.txt''; [void]$d.ShowDialog()'
  'Classic Open'  = 'Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.OpenFileDialog; $d.AutoUpgradeEnabled = $false; $d.InitialDirectory = ''C:\Demo''; $d.Filter = ''Text files|*.txt|All files|*.*''; [void]$d.ShowDialog()'
  'Browse Folder' = '$null = (New-Object -ComObject Shell.Application).BrowseForFolder(0, ''Pick a folder'', 0, 0)'
}
foreach ($k in @($scripts.Keys)) { $f = Join-Path $tmp ("dlg-" + ($k -replace ' ', '') + '.ps1'); $scripts[$k] | Set-Content $f -Encoding UTF8; $scripts[$k] = $f }
$pick = Join-Path $tmp 'dlg-SelectFolder.ps1'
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
'@ | Set-Content $pick -Encoding UTF8
$scripts.Insert(2, 'Select Folder', $pick)

function Get-WinClass([IntPtr]$h) { $s = New-Object System.Text.StringBuilder 256; [void][QpMx.U]::GetClassName($h, $s, 256); $s.ToString() }
function Get-WinText([IntPtr]$h) { $s = New-Object System.Text.StringBuilder 512; [void][QpMx.U]::GetWindowText($h, $s, 512); $s.ToString() }
# The folder a dialog shows: the breadcrumb's "Address: ..." text in a modern dialog, or the "Look in"
# box's text in a classic one.
function Shown-Folder([IntPtr]$d) {
  $script:shown = ''
  $cb = [QpMx.U+EnumProc]{
    param($h, $l)
    $c = Get-WinClass $h; $t = Get-WinText $h
    if ($c -eq 'ToolbarWindow32' -and $t -like 'Address:*') { $script:shown = $t.Substring(9).Trim(); return $false }
    if ($c -eq 'ComboBoxEx32' -and -not $script:shown -and $t) { $script:shown = $t }
    $true }
  [void][QpMx.U]::EnumChildWindows($d, $cb, [IntPtr]::Zero)
  $script:shown
}
function Close-Dialogs { for ($i = 0; $i -lt 4 -and [QpIn]::FindVisibleByClass('#32770') -ne [IntPtr]::Zero; $i++) { Send-DialogKeys '{ESC}' }; Start-Sleep 1 }
function Open-Dialog([string]$file) {
  Start-Process powershell.exe -ArgumentList '-NoProfile', '-STA', '-WindowStyle', 'Hidden', '-File', $file | Out-Null
  $deadline = (Get-Date).AddSeconds(15)
  while ([QpIn]::FindVisibleByClass('#32770') -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
  Start-Sleep 3
  [QpIn]::FindVisibleByClass('#32770')
}
function Width([IntPtr]$d) { $r = New-Object QpIn+RECT; [void][QpIn]::GetWindowRect($d, [ref]$r); $r.R - $r.L }
function Set-DialogMode([string]$mode) {
  if (Get-Process $QpApp -ErrorAction SilentlyContinue) { Start-Process $exe -ArgumentList '--exit' -Wait; Start-Sleep 3 }
  $s = Get-Content $settingsPath -Raw | ConvertFrom-Json
  if ($s.PSObject.Properties['dialogMode']) { $s.dialogMode = $mode } else { $s | Add-Member -NotePropertyName dialogMode -NotePropertyValue $mode }
  [IO.File]::WriteAllText($settingsPath, ($s | ConvertTo-Json -Depth 12))
  Start-Process $exe; Start-Sleep 8
}

foreach ($w in @((New-Object -ComObject Shell.Application).Windows())) { try { $w.Quit() } catch {} }
Close-Dialogs
"{0,-7} {1,-14} {2,-26} {3,-22} {4}" -f 'setting', 'dialog', 'pane on 3 opens', 'widths', 'pin click'
foreach ($mode in 'same', 'beside') {
  Set-DialogMode $mode
  foreach ($name in $scripts.Keys) {
    $kinds = @(); $widths = @(); $pin = ''
    for ($i = 0; $i -lt 3; $i++) {
      $d = Open-Dialog $scripts[$name]
      if ($d -eq [IntPtr]::Zero) { $kinds += 'no dialog'; continue }
      $kinds += (Get-DialogPaneKind); $widths += (Width $d)
      if ($i -eq 2) {
        if ($kinds[-1] -eq 'none') { $pin = 'no pane' }
        else {
          [void](Invoke-ClickName 'Apollo'); Start-Sleep 3
          $open = [QpMx.U]::IsWindow($d) -and [QpIn]::IsWindowVisible($d)
          $pin = if (-not $open) { 'DIALOG CLOSED' } else { $f = Shown-Folder $d; if ($f -like '*Apollo*') { "opened ($f)" } else { "stayed at '$f'" } }
        }
      }
      Close-Dialogs
    }
    $wnote = if (@($widths | Sort-Object -Unique).Count -le 1) { "same ($($widths[0]))" } else { "DRIFT $($widths -join '/')" }
    "{0,-7} {1,-14} {2,-26} {3,-22} {4}" -f $mode, $name, ($kinds -join ','), $wnote, $pin
  }
}
Set-DialogMode 'same'
"glitch lines this run:"
Get-Content (Join-Path $env:APPDATA "$QpApp\Logs\debug.log") | Where-Object { $_ -match '\[glitch\]|\[dialog\]' } | Select-Object -Last 8 | ForEach-Object { '  ' + $_.Substring([Math]::Max(0, $_.Length - 190)) }
