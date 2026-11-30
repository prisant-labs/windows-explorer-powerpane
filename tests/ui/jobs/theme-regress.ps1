# Suite job: the theme-switch regression checks for the pane colour (#134). The original checks
# expect the Settings window already open on the Pane page, so this preamble opens it first, then
# runs them unchanged.
. C:\PowerPaneKit\suite-lib.ps1
Close-Menu
[void](Invoke-ClickName 'Settings'); Start-Sleep -Seconds 5
[void](Invoke-ClickName 'Pane'); Start-Sleep -Seconds 2
# ---- original job body below ----
. C:\PowerPaneIO\lib\ux-audit.ps1

function Pane-Bg {
    $gear = Find-App 'Settings' @('Button') 3
    $g = $gear.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap 1, 1
    $gr = [System.Drawing.Graphics]::FromImage($bmp)
    $gr.CopyFromScreen([int]($g.X - 30), [int]($g.Y + $g.Height / 2), 0, 0, $bmp.Size); $gr.Dispose()
    $c = $bmp.GetPixel(0, 0); $bmp.Dispose(); return $c
}
function Swatch([string]$Like) {
    $win = Find-App 'PowerPane Settings' @('Window') 4
    foreach ($e in $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($e.Current.Name -like $Like -and @('Button', 'RadioButton', 'ListItem') -contains (Get-TypeName $e)) { return $e }
    }
    return $null
}

$before = Pane-Bg
"pane background, Default light: $before"
$sage = Swatch '*Sage*'
"sage swatch: $(if ($sage) { $sage.Current.Name } else { 'not found' })"
if ($sage) {
    [void](Click-El $sage); Start-Sleep -Seconds 2
    $after = Pane-Bg
    "pane background, Sage light: $after"
    Check 'a pane colour pick repaints the open pane' ($after.ToArgb() -ne $before.ToArgb())
    Save-Screen 'regress-01-sage-light'

    Set-AppsDark $true; Start-Sleep -Seconds 2
    $dark = Pane-Bg
    "pane background, Sage dark: $dark"
    Check 'Sage follows a live switch to dark' ((0.299 * $dark.R + 0.587 * $dark.G + 0.114 * $dark.B) -lt 90)
    Save-Screen 'regress-02-sage-dark'
    Set-AppsDark $false; Start-Sleep -Seconds 2

    $default = Swatch '*Default*'
    if ($default) { [void](Click-El $default); Start-Sleep -Seconds 2 }
    $back = Pane-Bg
    "pane background, back to Default light: $back"
    Check 'Default restores the original background' ($back.ToArgb() -eq $before.ToArgb())
}

$hc = [QpUx]::SetHighContrast($true); Start-Sleep -Seconds 8
"high contrast on: $hc, pane background: $(Pane-Bg)"
Save-Screen 'regress-03-high-contrast'
if ($hc) { [void][QpUx]::SetHighContrast($false); Start-Sleep -Seconds 8 }
"high contrast off, pane background: $(Pane-Bg)"
Save-Screen 'regress-04-after-high-contrast'
"done $(Get-Date -Format s)"
# ---- end of original job body ----
# lib\ux-audit.ps1's Check replaced suite-lib's, so count its FAIL lines through the runner instead:
# no RESULT line here, and the suite runner reads the PASS and FAIL lines.
