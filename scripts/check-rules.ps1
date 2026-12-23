# Checks the AGENTS.md hard rules that a build and the tests cannot see, so a pull request that
# breaks one fails CI instead of waiting for a reviewer to notice. Each rule here has been broken
# at least once by an edit that compiled and passed every test.
#   pwsh -File scripts/check-rules.ps1
# Exits 1 and lists every violation when a rule fails.
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]

function Get-SourceFiles([string]$dir, [string[]]$patterns) {
    Get-ChildItem -Path (Join-Path $root $dir) -Recurse -File -Include $patterns |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
}

function Get-RelativePath([System.IO.FileInfo]$file) {
    [System.IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
}

# 1. PowerPane.csproj is a legacy project that lists every file, so a .cs file missing from it is
#    silently left out of the build. The build still succeeds when nothing references the file yet.
$csproj = Get-Content (Join-Path $root 'PowerPane/PowerPane.csproj') -Raw
$listed = @{}
foreach ($m in [regex]::Matches($csproj, '<Compile\s+Include="([^"]+)"')) {
    $listed[$m.Groups[1].Value.Replace('\', '/').ToLowerInvariant()] = $true
}
$appDir = Join-Path $root 'PowerPane'
foreach ($f in Get-SourceFiles 'PowerPane' @('*.cs')) {
    $rel = [System.IO.Path]::GetRelativePath($appDir, $f.FullName).Replace('\', '/')
    if (-not $listed.ContainsKey($rel.ToLowerInvariant())) {
        $failures.Add("PowerPane/$rel is not listed in PowerPane/PowerPane.csproj. Add <Compile Include=""$($rel.Replace('/', '\'))"" />.")
    }
}

# 2. WinEventHook shares one native hook per event range. A direct SetWinEventHook call elsewhere
#    adds a second hook that the shared one cannot see or release.
$hookAllowed = @('PowerPane/Interop/WinEventHook.cs', 'PowerPane/Interop/NativeMethods.cs')
foreach ($f in Get-SourceFiles 'PowerPane' @('*.cs')) {
    $rel = Get-RelativePath $f
    if ($hookAllowed -contains $rel) { continue }
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        $code = ($line -split '//', 2)[0]
        if ($code -match '\bSetWinEventHook\s*\(') {
            $failures.Add("${rel}:$n calls SetWinEventHook directly. Use WinEventHook instead.")
        }
    }
}

# 3. Icon glyphs are private-use characters (U+E000 to U+F8FF). Some editors and tools drop them
#    without a trace, which once emptied every icon on the Settings Pane page. Files must spell
#    them as escapes: \uE713 in C#, &#xE713; in XAML. Every tracked text file is read, not only
#    code: AGENTS.md once taught this rule with the raw glyph as its example, so the example read
#    as "" to any tool that dropped it (#277). Files are chosen by extension, because the bytes of
#    an icon or an image can decode as private-use characters.
$textExtensions = @('.cs', '.xaml', '.md', '.ps1', '.psm1', '.iss', '.csproj', '.props', '.targets', '.config',
                    '.json', '.yml', '.yaml', '.txt', '.sh', '.py', '.xml', '.resx', '.manifest', '.sln', '.editorconfig')
$tracked = @(git -C $root ls-files 2>$null)
if ($LASTEXITCODE -eq 0 -and $tracked.Count -gt 0) {
    $glyphFiles = foreach ($t in $tracked) {
        $full = Join-Path $root $t
        $name = [System.IO.Path]::GetFileName($t)
        $ext = [System.IO.Path]::GetExtension($t).ToLowerInvariant()
        if (($textExtensions -contains $ext -or $textExtensions -contains $name.ToLowerInvariant()) -and (Test-Path -LiteralPath $full -PathType Leaf)) {
            Get-Item -LiteralPath $full
        }
    }
} else {
    # No git (an exported source tree): fall back to the code files, which is what this rule read
    # before it covered documentation.
    $glyphFiles = @(Get-SourceFiles 'PowerPane' @('*.cs', '*.xaml')) + @(Get-SourceFiles 'tests' @('*.cs'))
    $glyphScope = 'code files only, because git ls-files failed'
}
# Printed with the result, so a log shows which scan ran: a silent fallback would still say clean.
$glyphFiles = @($glyphFiles)
if (-not $glyphScope) { $glyphScope = 'tracked text files' }
$glyphScope = "$($glyphFiles.Count) $glyphScope"
foreach ($f in $glyphFiles) {
    $rel = Get-RelativePath $f
    $n = 0
    foreach ($line in [System.IO.File]::ReadAllLines($f.FullName)) {
        $n++
        foreach ($ch in $line.ToCharArray()) {
            if ([int]$ch -ge 0xE000 -and [int]$ch -le 0xF8FF) {
                $failures.Add(('{0}:{1} holds the private-use character U+{2:X4}. Write it as an escape.' -f $rel, $n, [int]$ch))
                break
            }
        }
    }
}

# 4. Tests touch only their own temporary directory. SettingsStore's default constructor points at
#    the real %APPDATA%\PowerPane folder.
foreach ($f in Get-SourceFiles 'tests' @('*.cs')) {
    $rel = Get-RelativePath $f
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        $code = ($line -split '//', 2)[0]
        if ($code -match 'new\s+SettingsStore\s*\(\s*\)') {
            $failures.Add("${rel}:$n uses SettingsStore's default constructor, which reads and writes the real settings folder. Pass a temporary directory.")
        }
    }
}

# 5. The "Add to PowerPane" verb is registered by three files in packaging/ that no compiler links: Installer.iss
#    (the installer), Install.ps1 (the manual install), and Uninstall.ps1 (the manual uninstall). A verb
#    added to one and not the others leaves a menu entry that installs but never uninstalls, or the
#    reverse. Each file must name the same set of PowerPanePin class keys, and none may keep the old
#    "Pin to PowerPane" text.
function Get-VerbKeys([string]$file, [string]$pattern) {
    $text = Get-Content (Join-Path $root "packaging\$file") -Raw
    $keys = @()
    foreach ($m in [regex]::Matches($text, $pattern)) { $keys += $m.Groups[1].Value }
    return @($keys | Sort-Object -Unique)
}
$verbSets = [ordered]@{
    'Installer.iss' = Get-VerbKeys 'Installer.iss' 'Software\\Classes\\(.+?)\\shell\\PowerPanePin"'
    'Install.ps1'   = Get-VerbKeys 'Install.ps1' "Register-AddVerb\s+'([^']+)'"
}
$uninstallText = Get-Content (Join-Path $root 'packaging\Uninstall.ps1') -Raw
$uninstallList = [regex]::Match($uninstallText, '\$classKey\s+in\s+@\(([^)]*)\)')
$uninstallKeys = @()
if ($uninstallList.Success) {
    foreach ($m in [regex]::Matches($uninstallList.Groups[1].Value, "'([^']+)'")) { $uninstallKeys += $m.Groups[1].Value }
}
$verbSets['Uninstall.ps1'] = @($uninstallKeys | Sort-Object -Unique)
$reference = ($verbSets['Installer.iss'] -join ', ')
foreach ($name in $verbSets.Keys) {
    $found = ($verbSets[$name] -join ', ')
    if ($verbSets[$name].Count -eq 0) {
        $failures.Add("$name registers no PowerPanePin verb keys, or check-rules cannot read them.")
    } elseif ($found -ne $reference) {
        $failures.Add("$name names the PowerPanePin keys [$found], but Installer.iss names [$reference]. The three files must register and remove the same keys.")
    }
}
foreach ($name in @('Installer.iss', 'Install.ps1', 'Uninstall.ps1')) {
    $n = 0
    foreach ($line in Get-Content (Join-Path $root "packaging\$name")) {
        $n++
        if ($line -match 'Pin to PowerPane') {
            $failures.Add("${name}:$n still says ""Pin to PowerPane"". The verb is ""Add to PowerPane"".")
        }
    }
}

# 6. Install.ps1 and Uninstall.ps1 install and remove PowerPane by hand, and nothing runs them in CI,
#    so they drifted from the setup program unseen: they force-killed the app, which the watchdog
#    answers with a relaunch, killed it before checking a build existed, and installed only the exe.
#    The scripts are read with the PowerShell parser, so a comment that
#    names a forbidden command does not count and a script that no longer parses fails here.
function Read-PowerShellAst([string]$name) {
    $tokens = $null; $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root "packaging\$name"), [ref]$tokens, [ref]$errors)
    foreach ($e in $errors) { $failures.Add("packaging/${name}:$($e.Extent.StartLineNumber) does not parse: $($e.Message)") }
    return $ast
}

# A step written in the script body, not inside a function definition, whose position says when it runs.
function Get-BodyCommands($ast, [string[]]$names) {
    @($ast.FindAll({
        param($node)
        if ($node -isnot [System.Management.Automation.Language.CommandAst]) { return $false }
        if ($names -notcontains $node.GetCommandName()) { return $false }
        for ($p = $node.Parent; $p; $p = $p.Parent) {
            if ($p -is [System.Management.Automation.Language.FunctionDefinitionAst]) { return $false }
        }
        return $true
    }, $true) | Sort-Object { $_.Extent.StartOffset })
}

function Get-FirstOffset($commands) {
    if ($commands.Count -eq 0) { return [int]::MaxValue }
    return $commands[0].Extent.StartOffset
}

$manualScripts = [ordered]@{ 'Install.ps1' = (Read-PowerShellAst 'Install.ps1'); 'Uninstall.ps1' = (Read-PowerShellAst 'Uninstall.ps1') }
foreach ($name in $manualScripts.Keys) {
    $ast = $manualScripts[$name]
    # A kill reads as a crash to the watchdog and skips the layout restore. Close the app with --exit.
    $kills = $ast.FindAll({
        param($node)
        $node -is [System.Management.Automation.Language.CommandAst] -and
            @('Stop-Process', 'spps', 'kill', 'taskkill', 'taskkill.exe') -contains $node.GetCommandName()
    }, $true)
    foreach ($k in $kills) {
        $failures.Add("packaging/${name}:$($k.Extent.StartLineNumber) stops PowerPane with $($k.GetCommandName()). Close it with --exit, as Installer.iss does.")
    }
    $exitArgs = $ast.FindAll({
        param($node)
        $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and $node.Value -eq '--exit'
    }, $true)
    if (@($exitArgs).Count -eq 0) {
        $failures.Add("packaging/$name never passes --exit, so it cannot close a running PowerPane cleanly.")
    }
}

# Install.ps1 must find every file before it closes the app, and close the app before it copies.
$installAst = $manualScripts['Install.ps1']
$findAt = Get-FirstOffset (Get-BodyCommands $installAst @('Find-Payload'))
$stopAt = Get-FirstOffset (Get-BodyCommands $installAst @('Stop-PowerPane'))
$copyAt = Get-FirstOffset (Get-BodyCommands $installAst @('Copy-Item'))
if ($findAt -eq [int]::MaxValue -or $stopAt -eq [int]::MaxValue) {
    $failures.Add('packaging/Install.ps1 must call Find-Payload and then Stop-PowerPane, or check-rules cannot read the order.')
} elseif (-not ($findAt -lt $stopAt -and $stopAt -lt $copyAt)) {
    $failures.Add('packaging/Install.ps1 must find every file (Find-Payload), then close the app (Stop-PowerPane), then copy. A missing build must leave the running copy alone.')
}

# Uninstall.ps1 must close the app before it removes anything.
$uninstallAst = $manualScripts['Uninstall.ps1']
$stopAt = Get-FirstOffset (Get-BodyCommands $uninstallAst @('Stop-PowerPane'))
$removeAt = Get-FirstOffset (Get-BodyCommands $uninstallAst @('Remove-Item', 'Remove-ItemProperty'))
if ($stopAt -eq [int]::MaxValue -or $stopAt -gt $removeAt) {
    $failures.Add('packaging/Uninstall.ps1 must close the app (Stop-PowerPane) before it removes anything.')
}
$deleteVerbAt = $uninstallAst.FindAll({
    param($node)
    $node -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and $node.Member.Value -eq 'DeleteSubKeyTree'
}, $true) | ForEach-Object { $_.Extent.StartOffset } | Sort-Object | Select-Object -First 1
if ($null -ne $deleteVerbAt -and $stopAt -gt $deleteVerbAt) {
    $failures.Add('packaging/Uninstall.ps1 must close the app (Stop-PowerPane) before it removes the verb keys.')
}

# Install.ps1 must install the same files, under the same names, as Installer.iss's [Files] section.
$issFiles = @()
foreach ($line in Get-Content (Join-Path $root 'packaging\Installer.iss')) {
    if ($line -notmatch '^\s*Source:\s*"([^"]+)"') { continue }
    $source = $Matches[1].Replace('{#MyAppExe}', 'PowerPane.exe')
    if ($line -match 'DestName:\s*"([^"]+)"') { $issFiles += $Matches[1] }
    else { $issFiles += [System.IO.Path]::GetFileName($source.Replace('\', '/')) }
}
$issFiles = @($issFiles | Sort-Object -Unique)
$payloadAssign = $installAst.FindAll({
    param($node)
    $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
        $node.Left -is [System.Management.Automation.Language.VariableExpressionAst] -and
        $node.Left.VariablePath.UserPath -eq 'payload'
}, $true) | Select-Object -First 1
$scriptFiles = @()
if ($payloadAssign) {
    $table = $payloadAssign.Right.Find({ param($node) $node -is [System.Management.Automation.Language.HashtableAst] }, $true)
    if ($table) {
        foreach ($pair in $table.KeyValuePairs) {
            if ($pair.Item1 -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $scriptFiles += $pair.Item1.Value }
        }
    }
}
$scriptFiles = @($scriptFiles | Sort-Object -Unique)
if ($issFiles.Count -eq 0) {
    $failures.Add('packaging/Installer.iss installs no files, or check-rules cannot read its [Files] section.')
} elseif ($scriptFiles.Count -eq 0) {
    $failures.Add('packaging/Install.ps1 has no $payload table, or check-rules cannot read it.')
} elseif (($scriptFiles -join ', ') -ne ($issFiles -join ', ')) {
    $failures.Add("packaging/Install.ps1 installs [$($scriptFiles -join ', ')], but Installer.iss installs [$($issFiles -join ', ')]. The two must install the same files.")
}

# The Start menu shortcut has one name in three places: ShortcutRepair.LinkName, which the app writes
# at every start, Installer.iss's [Icons] entry, and Uninstall.ps1, which removes it. A mismatch leaves
# two shortcuts, or one that outlives the uninstall.
$repairText = Get-Content (Join-Path $root 'PowerPane/Services/ShortcutRepair.cs') -Raw
$linkMatch = [regex]::Match($repairText, 'LinkName\s*=\s*"([^"]+)"')
$issText = Get-Content (Join-Path $root 'packaging\Installer.iss') -Raw
$appNameMatch = [regex]::Match($issText, '#define\s+MyAppName\s+"([^"]+)"')
if (-not $linkMatch.Success -or -not $appNameMatch.Success) {
    $failures.Add('check-rules cannot read ShortcutRepair.LinkName or Installer.iss''s MyAppName.')
} else {
    $linkName = $linkMatch.Groups[1].Value
    if ("$($appNameMatch.Groups[1].Value).lnk" -ne $linkName) {
        $failures.Add("Installer.iss names the Start menu shortcut ""$($appNameMatch.Groups[1].Value).lnk"", but ShortcutRepair.LinkName is ""$linkName"".")
    }
    $linkInUninstall = $uninstallAst.FindAll({
        param($node)
        $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and $node.Value -eq $linkName
    }, $true)
    if (@($linkInUninstall).Count -eq 0) {
        $failures.Add("packaging/Uninstall.ps1 does not name the Start menu shortcut ""$linkName"" (ShortcutRepair.LinkName), so the uninstall leaves it behind.")
    }
}

# 7. Windows PowerShell 5.1 runs the UI kit and its jobs, and it reads a file without a byte-order mark as
#    ANSI, so one accented character or dash changes what a job types or compares. Many editors and tools
#    write no mark. Only tracked files count: the copies under tests/ui/out are written by the runner.
if ($tracked.Count -gt 0) {
    $uiScripts = @($tracked | Where-Object { $_ -like 'tests/ui/*.ps1' })
} else {
    $uiScripts = @(Get-SourceFiles 'tests/ui' @('*.ps1') | ForEach-Object { Get-RelativePath $_ } | Where-Object { $_ -notlike 'tests/ui/out/*' })
}
foreach ($rel in $uiScripts) {
    $full = Join-Path $root $rel
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
    $bytes = [System.IO.File]::ReadAllBytes($full)
    if ($bytes.Length -lt 3 -or $bytes[0] -ne 0xEF -or $bytes[1] -ne 0xBB -or $bytes[2] -ne 0xBF) {
        $failures.Add("$rel has no UTF-8 byte-order mark, so Windows PowerShell 5.1 reads it as ANSI. Save it as UTF-8 with a byte-order mark.")
    }
}

# 8. tests/ui/ci.txt and tests/ui/suite.txt are edited by hand. A job that only the runner knows is never
#    run before a release, and two jobs with one name share their log files. The lists are read by the
#    suite's own reader, so this check and the runners cannot disagree about a line.
$uiLists = [ordered]@{}
try {
    . (Join-Path $root 'tests/ui/common/suite-list.ps1')
    $uiListNames = @('suite.txt', 'ci.txt')
} catch {
    # Without the reader there are no lists, so rules 8 and 9 have nothing to check. The run fails here, and
    # still prints what the other rules found.
    $uiListNames = @()
    $failures.Add("tests/ui/common/suite-list.ps1 cannot be loaded, so rules 8 and 9 did not run: $($_.Exception.Message -replace '\s+', ' ')")
}
foreach ($name in $uiListNames) {
    try { $uiLists[$name] = @(Read-SuiteList (Join-Path $root "tests/ui/$name") (Join-Path $root 'tests/ui') $null) }
    catch { $uiLists[$name] = @(); $failures.Add("tests/ui/$name cannot be read: $($_.Exception.Message)") }
    foreach ($group in @($uiLists[$name] | Group-Object Name | Where-Object { $_.Count -gt 1 })) {
        $failures.Add("tests/ui/$name lists the job $($group.Name) $($group.Count) times. Each name must be unique.")
    }
}
foreach ($job in $uiLists['ci.txt']) {
    $twin = @($uiLists['suite.txt'] | Where-Object { $_.Name -eq $job.Name })
    if ($twin.Count -eq 0) {
        $failures.Add("tests/ui/ci.txt lists the job $($job.Name), but tests/ui/suite.txt does not. Every runner job must also run in the Sandbox.")
    } elseif ($twin.File -notcontains $job.File) {
        $failures.Add("tests/ui/ci.txt and tests/ui/suite.txt give the job $($job.Name) different scripts.")
    }
}

# 9. A known pattern lets a failing check pass, and accepting one is the maintainer's decision. A new one
#    therefore needs an edit here too, where a review sees it. This cannot see a pattern that was widened.
$knownAllowed = @{ 'suite.txt' = @('beside-edges'); 'ci.txt' = @('settings', 'beside-edges') }
foreach ($name in $uiLists.Keys) {
    foreach ($job in $uiLists[$name]) {
        if ($job.KnownPattern -and $knownAllowed[$name] -notcontains $job.Name) {
            $failures.Add("tests/ui/$name gives the job $($job.Name) a known pattern. Accepting a new known failure is the maintainer's decision.")
        }
    }
}

# 10. ci.yml holds build-and-test, the one required check. The UI suite can fail for reasons that have
#     nothing to do with a change, so it stays in its own optional workflow.
$n = 0
foreach ($line in Get-Content (Join-Path $root '.github/workflows/ci.yml')) {
    $n++
    if ($line -match 'tests[\\/]+ui\b') {
        $failures.Add(".github/workflows/ci.yml:$n names tests/ui. The UI suite never runs in build-and-test.")
    }
}

# 11. Every lane post names its job, and the slow-job and failure lines in the log print that name. A
#     slow-job line once named only its lane, and finding the job took timing analysis (#375). The name
#     must be a fixed literal on the same line as the call, so no path and nothing a user typed can
#     reach the log through it. PostUI is not a lane job. WorkQueue.cs declares the methods and passes
#     the name through, so it is skipped. The match is case-sensitive, unlike -match.
$postCall = [regex]'\b(?:WorkQueue\.Post(?!UI\b)\w*|\w*[Ll]ane\.Post)\s*\('
foreach ($f in Get-SourceFiles 'PowerPane' @('*.cs')) {
    $rel = Get-RelativePath $f
    if ($rel -eq 'PowerPane/Services/WorkQueue.cs') { continue }
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        $code = ($line -split '//', 2)[0]
        foreach ($m in $postCall.Matches($code)) {
            if ($code.Substring($m.Index + $m.Length) -cnotmatch '^"[a-z][a-z0-9-]*",') {
                $failures.Add("${rel}:$n posts a lane job without a literal name. Start the call with a fixed name such as ""recent-query"", on the same line.")
            }
        }
    }
}

# 12. In inside mode a pane's UI thread shares Explorer's input queue, so starting a program, or writing a
#     shortcut to a target that may be on a dead share, can stall Explorer too (#379). Code under
#     PowerPane/UI/ starts programs through Launcher, opens a new window through OpenNewWindowAsync, and
#     writes shortcuts through a group edit. SetPinTarget is called only on the store that PostEdit passes
#     in, never on App.Groups. Services/ is left out, because many program starts are right there. The
#     match is case-sensitive, unlike -match.
$uiBlocking = [regex]'\bProcess\.Start\s*\(|\bOpenNewWindow\s*\(|\bShellLink\.Create\s*\(|\bGroups\??\.SetPinTarget\s*\('
foreach ($f in Get-SourceFiles 'PowerPane/UI' @('*.cs')) {
    $rel = Get-RelativePath $f
    $n = 0
    foreach ($line in Get-Content $f.FullName) {
        $n++
        $code = ($line -split '//', 2)[0]
        foreach ($m in $uiBlocking.Matches($code)) {
            $call = $m.Value.TrimEnd([char[]]'( ')
            $failures.Add("${rel}:$n calls $call directly. Under PowerPane/UI/, use Launcher, OpenNewWindowAsync, or a PostEdit on App.Groups.")
        }
    }
}

# 13. Launcher's public methods are what keep those starts off the UI thread, and no test calls them,
#     because they would start a program. So each one must be a single call that passes its default
#     post: a method handed its own post runs the start on the thread that clicked, and every test
#     still passes.
$launcherCode = (Get-Content (Join-Path $root 'PowerPane/Services/Launcher.cs') |
    ForEach-Object { ($_ -split '//', 2)[0] }) -join "`n"
$launcherPosts = [ordered]@{
    'Open(string target)'                            = 'DefaultOpenPost'
    'StartProgram(string exePath, string arguments)' = 'DefaultStartPost'
}
foreach ($signature in $launcherPosts.Keys) {
    $post = $launcherPosts[$signature]
    $pattern = 'public static void ' + [regex]::Escape($signature) + '\s*\{\s*\w+\([^;{}]*\b' + $post + '\b[^;{}]*\);\s*\}'
    if ($launcherCode -cnotmatch $pattern) {
        $failures.Add("PowerPane/Services/Launcher.cs: the public $signature must be one call that passes $post, so the start runs on the launch lane.")
    }
}
# A new method that started a program where it is called would pass the check above and rule 12. So every
# other public or internal method there takes the post it starts through, as the two test seams do.
$launcherMethod = [regex]'\b(?:public|internal)\s+static\s+[^=;{}()]*?\b(\w+)\s*\(([^()]*)\)'
foreach ($m in $launcherMethod.Matches($launcherCode)) {
    $parameters = ($m.Groups[2].Value -replace '\s+', ' ').Trim()
    $signature = "$($m.Groups[1].Value)($parameters)"
    if ($launcherPosts.Contains($signature) -or $parameters -cmatch '\bAction<Action> post\b') { continue }
    $failures.Add("PowerPane/Services/Launcher.cs: $signature takes no post. A new way in must post to the launch lane, so add it to rule 13 in scripts/check-rules.ps1.")
}

if ($failures.Count -gt 0) {
    Write-Host "check-rules: $($failures.Count) violation(s) of the rules in AGENTS.md"
    $failures | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "check-rules: clean (glyph scan read $glyphScope)"
# Explicit, so a caller that reads $LASTEXITCODE sees 0. A script that ends without exit leaves it
# unset in a fresh shell, which test.ps1 would read as a failure.
exit 0
