using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using PowerPane.Interop;

namespace PowerPane.Services
{
    /// <summary>Runs one quick action (quick actions, first version) against a folder. Called only from a
    /// delegate already posted to <see cref="WorkQueue"/>: the pane's Quick actions section resolves
    /// "the folder the host Explorer window shows" through a cross-process Shell COM call first, and
    /// a pinned row's "Quick actions" submenu already knows its own folder synchronously but still
    /// posts here, because the existence check and every action's own disk or process work must stay
    /// off the UI thread the same way. The one exception is the clipboard write a copy action makes:
    /// that hops back to the UI thread, because Clipboard.SetText needs an STA thread with a message
    /// pump, which the general WorkQueue lane -- an STA thread created only to satisfy the shell COM
    /// calls other actions and sections use -- does not have.</summary>
    internal static class QuickActionRunner
    {
        /// <summary>Runs any action. Returns a short message for the row to show when the action could
        /// not do what was asked, or null. <paramref name="selection"/> is what a custom command acts on
        /// when it holds anything, and the folder is used otherwise.</summary>
        public static string Run(QuickActionDefinition def, string folder, IList<string> selection)
        {
            if (def == null) return null;
            if (def.Kind == QuickActionKind.Toggle) return ExplorerViewOptions.Toggle(def.Id);
            if (def.Kind == QuickActionKind.Custom) return RunCustom(def, folder, selection);
            if (def.Kind == QuickActionKind.Selection) return RunOnSelection(def, folder, selection);
            if (def.Kind == QuickActionKind.CopyPath && selection != null && selection.Count > 0
                && QuickActionLibrary.SelectionCopyId(def.Id) != null)
                return CopySelection(def.Id, selection);
            Run(def.Id, folder);
            return null;
        }

        /// <summary>Runs an action against an Explorer window, the way its pane row and the quick switcher
        /// both do: the folder and, for an action that uses it, the selection are read now, and a failed
        /// selection read stops the action rather than falling back to the folder. For a copy action,
        /// the selection Explorer makes by itself after a move up counts as no selection. Cross-process
        /// COM, so the caller is already on the general work lane.</summary>
        public static string RunInWindow(QuickActionDefinition def, IntPtr hostWindow)
        {
            if (def == null) return null;
            // A toggle belongs to no folder, so it skips the cross-process folder read.
            if (def.Kind == QuickActionKind.Toggle) return ExplorerViewOptions.Toggle(def.Id);
            var folder = ExplorerNavigator.GetCurrentPath(hostWindow);
            List<string> selection = null;
            var status = SelectionReadStatus.Ok;
            if (QuickActionLibrary.UsesSelection(def))
                status = ExplorerNavigator.GetSelectedPaths(hostWindow, out selection);
            string problem = SelectionProblem(status);
            if (problem != null) return problem;

            if (def.Kind == QuickActionKind.CopyPath
                && WindowFolderHistory.IsUpSelection(folder, selection, WindowFolderHistory.Recent(hostWindow)))
            {
                Log.Info("quick action '" + def.Id + "': the one selected folder is the one just left; copying the folder.");
                selection = null;
            }
            WindowFolderHistory.Record(hostWindow, folder);
            return Run(def, folder, selection);
        }

        /// <summary>The clipboard text a copy action makes: each selected item in the action's format,
        /// one per line, when it has a per-item form and anything is selected, or else the folder's.
        /// Null when there is nothing sensible to copy.</summary>
        internal static string CopyTextFor(string actionId, string folder, IList<string> selection)
        {
            string selectionId = QuickActionLibrary.SelectionCopyId(actionId);
            if (selectionId != null && selection != null && selection.Count > 0)
                return SelectionTextFor(selectionId, selection);
            return string.IsNullOrEmpty(folder) ? null : ClipboardTextFor(actionId, folder);
        }

        private static string CopySelection(string actionId, IList<string> selection)
        {
            string text = CopyTextFor(actionId, null, selection);
            if (text == null)
            {
                Log.Info("quick action '" + actionId + "': nothing to copy for this selection.");
                return "Nothing to copy";
            }
            WorkQueue.PostUI(() => CopyToClipboard(text));
            return null;
        }

        internal const string NothingSelected = "Nothing selected";

        /// <summary>The row's message when the selection could not be used, or null when it could. An
        /// action stops on either problem and never falls back to the folder, which is not what someone
        /// with files selected asked for.</summary>
        internal static string SelectionProblem(SelectionReadStatus status)
        {
            switch (status)
            {
                case SelectionReadStatus.TooMany: return "Too many selected (limit " + ExplorerNavigator.MaxSelectedItems + ")";
                case SelectionReadStatus.Failed: return "Could not read the selection";
                default: return null;
            }
        }

        /// <summary>Runs a selection action (#191). Saying "Nothing selected" is the point of the
        /// message path here: the row cannot grey itself out ahead of time, because nothing tells the
        /// pane when a selection changes.</summary>
        private static string RunOnSelection(QuickActionDefinition def, string folder, IList<string> selection)
        {
            if (selection == null || selection.Count == 0) return NothingSelected;
            if (def.Id == "open-selected-vscode") return OpenSelectionInVsCode(folder, selection);

            string text = SelectionTextFor(def.Id, selection);
            if (text == null)
            {
                Log.Info("quick action '" + def.Id + "': nothing to copy for this selection.");
                return "Nothing to copy";
            }
            WorkQueue.PostUI(() => CopyToClipboard(text));
            return null;
        }

        /// <summary>The clipboard text for a selection: each item in the matching folder format, one per
        /// line. An item with no such form, such as a network path asked for as a WSL path, is skipped,
        /// and null means no item had one.</summary>
        internal static string SelectionTextFor(string actionId, IList<string> items)
        {
            string format;
            switch (actionId)
            {
                case "copy-selected-names": format = "copy-folder-name"; break;
                case "copy-selected-paths": format = "copy-path"; break;
                case "copy-selected-quoted": format = "copy-path-quoted"; break;
                case "copy-selected-forward": format = "copy-path-forward"; break;
                case "copy-selected-wsl": format = "copy-path-wsl"; break;
                case "copy-selected-urls": format = "copy-file-url"; break;
                case "copy-selected-markdown": format = "copy-markdown-link"; break;
                default: return null;
            }
            var lines = new List<string>();
            foreach (var item in items)
            {
                string line = ClipboardTextFor(format, item);
                if (line != null) lines.Add(line);
            }
            return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null;
        }

        private static string OpenSelectionInVsCode(string folder, IList<string> selection)
        {
            string codeExe = QuickActionLibrary.FindCodeExe();
            if (codeExe == null)
            {
                Log.Info("quick action 'open-selected-vscode': 'code' is not on PATH.");
                return "Visual Studio Code not found";
            }
            var arguments = new List<string>();
            foreach (var item in selection) arguments.Add(QuickActionLibrary.QuoteArgument(item));
            string joined = string.Join(" ", arguments);
            if (joined.Length > CustomCommandTemplate.MaxCommandLineLength) return "Too many items for one command.";
            try
            {
                var start = new ProcessStartInfo(codeExe) { Arguments = joined, UseShellExecute = false };
                // A search-results window has no folder of its own, and its selection is still usable.
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) start.WorkingDirectory = folder;
                Process.Start(start);
                Log.Info("quick action 'open-selected-vscode': opened " + selection.Count + " item(s).");
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("quick action 'open-selected-vscode'", ex);
                return "Could not start Visual Studio Code";
            }
        }

        /// <summary>Starts a custom command (#190): directly, as the user, in the folder, with the
        /// argument string CustomCommandTemplate built. Never through cmd /c, and never elevated.</summary>
        private static string RunCustom(QuickActionDefinition def, string folder, IList<string> selection)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                Log.Info("custom command '" + def.Name + "': the folder '" + folder + "' is not available.");
                return "Folder not available";
            }
            IList<string> targets = selection != null && selection.Count > 0 ? selection : new[] { folder };
            var line = CustomCommandTemplate.Build(def.Template, targets, folder, QuickActionLibrary.FindOnPath);
            if (line.Error != null)
            {
                Log.Info("custom command '" + def.Name + "': " + line.Error);
                return line.Error;
            }
            try
            {
                Process.Start(new ProcessStartInfo(line.Program)
                {
                    Arguments = line.Arguments,
                    WorkingDirectory = folder,
                    UseShellExecute = false
                });
                Log.Info("custom command '" + def.Name + "': started '" + line.Program + "' in '" + folder + "'.");
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("custom command '" + def.Name + "'", ex);
                return "Could not start " + def.Name;
            }
        }

        public static void Run(string actionId, string folder)
        {
            Run(actionId, folder, Directory.Exists, text => WorkQueue.PostUI(() => CopyToClipboard(text)));
        }

        /// <summary>Runs an action on one folder. A copy action needs only the folder's name, so it asks
        /// nothing of the disk: the path of a folder that is gone is still worth copying, and a check on a
        /// share that does not answer would hold the lane until the network gives up (#381). Every other
        /// action needs the folder to be there. exists and copy are seams for tests.</summary>
        internal static void Run(string actionId, string folder, Func<string, bool> exists, Action<string> copy)
        {
            if (string.IsNullOrEmpty(folder))
            {
                Log.Info("quick action '" + actionId + "': the current folder is not known.");
                return;
            }

            var def = QuickActionLibrary.Find(actionId);
            if (def == null) { Log.Info("quick action: unknown id '" + actionId + "'."); return; }

            bool copies = def.Kind == QuickActionKind.CopyPath;
            // A window on This PC gives a shell name such as ::{GUID}, which is no path. The disk check below
            // is what keeps such a name off the clipboard, so only a real path skips it.
            if (copies && ExplorerNavigator.IsFileSystemPath(folder)) { CopyFolder(actionId, folder, copy); return; }

            if (!exists(folder))
            {
                Log.Info("quick action '" + actionId + "': '" + folder + "' no longer exists.");
                return;
            }

            if (copies) CopyFolder(actionId, folder, copy);
            else RunSideEffect(actionId, folder);
        }

        private static void CopyFolder(string actionId, string folder, Action<string> copy)
        {
            string text = ClipboardTextFor(actionId, folder);
            if (text == null) Log.Info("quick action '" + actionId + "': nothing to copy for '" + folder + "'.");
            else copy(text);
        }

        /// <summary>The text a copy action puts on the clipboard for <paramref name="folder"/>, or
        /// null when this id/folder combination has nothing sensible to copy -- today, only a WSL
        /// path request against a UNC folder or a folder with no drive letter.</summary>
        internal static string ClipboardTextFor(string actionId, string folder)
        {
            switch (actionId)
            {
                case "copy-path": return folder;
                case "copy-path-quoted": return QuickActionLibrary.ToQuoted(folder);
                case "copy-path-forward": return QuickActionLibrary.ToForwardSlashes(folder);
                case "copy-path-wsl": return QuickActionLibrary.ToWslPath(folder);
                case "copy-markdown-link": return QuickActionLibrary.ToMarkdownLink(folder);
                case "copy-folder-name": return QuickActionLibrary.Leaf(folder);
                case "copy-parent-path": return QuickActionLibrary.ParentPath(folder);
                case "copy-file-url": return QuickActionLibrary.ToFileUrl(folder);
                case "copy-cd-powershell": return QuickActionLibrary.ToPowerShellChangeDirectory(folder);
                default: return null;
            }
        }

        private static void CopyToClipboard(string text)
        {
            try { Clipboard.SetText(text); }
            catch (ExternalException ex) { Log.Error("quick action clipboard write (clipboard busy)", ex); }
            catch (Exception ex) { Log.Error("quick action clipboard write", ex); }
        }

        // ---- new-item and open-tool actions: disk and process work, already off the UI thread ----

        private static void RunSideEffect(string actionId, string folder)
        {
            switch (actionId)
            {
                case "new-text-file": NewTextFile(folder); break;
                case "new-markdown-file": NewMarkdownFile(folder); break;
                case "new-dated-folder": NewDatedFolder(folder); break;
                case "new-powershell-script": NewFile(actionId, folder, "script", ".ps1", QuickActionLibrary.PowerShellScriptContent()); break;
                case "new-readme": NewFile(actionId, folder, "README", ".md", QuickActionLibrary.ReadmeContent(folder)); break;
                // The whole name goes in baseName, so a second copy reads ".gitignore (2)" and never
                // " (2).gitignore", which Git would not recognize either way but which reads worse.
                case "new-gitignore": NewFile(actionId, folder, ".gitignore", string.Empty, QuickActionLibrary.GitignoreContent()); break;
                case "open-terminal": OpenTerminal(folder); break;
                case "open-vscode": OpenVsCode(folder); break;
                case "open-powershell": OpenPowerShell(folder); break;
                case "open-wsl": OpenWsl(folder); break;
                case "pin-folder": PinFolder(folder); break;
                default: Log.Info("quick action: unknown id '" + actionId + "'."); break;
            }
        }

        // UniqueFileName/UniqueFolderName only check whether a name is free; nothing holds that name
        // reserved between the check and the create call below it, so two quick clicks (or a second
        // process) can both pick the same candidate. A capped retry loop, not a single attempt, is
        // what actually keeps the "never overwrite" promise under that race.
        private const int MaxUniqueNameAttempts = 100;

        private static void NewTextFile(string folder)
        {
            try
            {
                string path;
                if (TryCreateUniqueFile(folder, "New Text Document", ".txt", string.Empty, out path))
                    Log.Info("quick action 'new-text-file': created '" + path + "'.");
                else
                    Log.Error("quick action 'new-text-file': could not find a free name in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'new-text-file'", ex); }
        }

        private static void NewMarkdownFile(string folder)
        {
            try
            {
                // InvariantCulture, not the current thread's culture: a non-Gregorian calendar (e.g.
                // Thai Buddhist, th-TH) would otherwise put a different year in the name.
                string baseName = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-untitled";
                string path;
                if (TryCreateUniqueFile(folder, baseName, ".md", "# Untitled" + Environment.NewLine, out path))
                    Log.Info("quick action 'new-markdown-file': created '" + path + "'.");
                else
                    Log.Error("quick action 'new-markdown-file': could not find a free name in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'new-markdown-file'", ex); }
        }

        private static void NewFile(string actionId, string folder, string baseName, string extension, string content)
        {
            try
            {
                string path;
                if (TryCreateUniqueFile(folder, baseName, extension, content, out path))
                    Log.Info("quick action '" + actionId + "': created '" + path + "'.");
                else
                    Log.Error("quick action '" + actionId + "': could not find a free name in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action '" + actionId + "'", ex); }
        }

        /// <summary>Creates a file holding <paramref name="content"/> under a name
        /// <see cref="QuickActionLibrary.UniqueFileName"/> reports free, retrying with the next
        /// candidate (up to <see cref="MaxUniqueNameAttempts"/>) whenever <see cref="FileMode.CreateNew"/>
        /// finds that name already taken -- which only an exclusive create-or-fail open can detect
        /// reliably, since a plain existence check followed by <see cref="File.WriteAllText"/> would
        /// silently overwrite whatever had just appeared there.</summary>
        private static bool TryCreateUniqueFile(string folder, string baseName, string extension, string content, out string createdPath)
        {
            for (int attempt = 0; attempt < MaxUniqueNameAttempts; attempt++)
            {
                string path = QuickActionLibrary.UniqueFileName(folder, baseName, extension);
                try
                {
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    using (var writer = new StreamWriter(stream))
                        writer.Write(content);
                    createdPath = path;
                    return true;
                }
                catch (IOException)
                {
                    // Somebody else (another click, another process) created this exact name between
                    // UniqueFileName's check and here; ask it for the next candidate instead of
                    // overwriting what just appeared.
                }
            }
            createdPath = null;
            return false;
        }

        private static void NewDatedFolder(string folder)
        {
            try
            {
                // InvariantCulture for the same reason as NewMarkdownFile above.
                string baseName = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                for (int attempt = 0; attempt < MaxUniqueNameAttempts; attempt++)
                {
                    string path = QuickActionLibrary.UniqueFolderName(folder, baseName);
                    if (TryCreateDirectoryExclusive(path))
                    {
                        Log.Info("quick action 'new-dated-folder': created '" + path + "'.");
                        return;
                    }
                    // Somebody else (another click, another process) created this exact name between
                    // UniqueFolderName's check and here; ask it for the next candidate instead of
                    // reusing what just appeared.
                }
                Log.Error("quick action 'new-dated-folder': could not find a free name in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'new-dated-folder'", ex); }
        }

        // Directory.CreateDirectory cannot tell "I created it" apart from "it was already there" --
        // it succeeds silently either way, which is exactly how two near-simultaneous calls can both
        // "succeed" on the identical path and collapse into one folder. The underlying Win32
        // CreateDirectoryW does distinguish the two cases (ERROR_ALREADY_EXISTS the second time), so
        // this P/Invoke, not .NET's own wrapper, is what the retry loop above can actually trust.
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateDirectoryW(string lpPathName, IntPtr lpSecurityAttributes);

        private const int ErrorAlreadyExists = 183;

        /// <summary>True only if this call is the one that actually created <paramref name="path"/>;
        /// false (never throwing for this one reason) if it already existed, so the caller can treat
        /// that as "somebody else just took this name" and try the next candidate.</summary>
        private static bool TryCreateDirectoryExclusive(string path)
        {
            if (CreateDirectoryW(path, IntPtr.Zero)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == ErrorAlreadyExists) return false;
            throw new IOException("Could not create '" + path + "' (Win32 error " + error + ").");
        }

        /// <summary>wt.exe when it is on PATH, else powershell.exe, started directly through
        /// ProcessStartInfo with its own argument list -- never "cmd /c" -- so a folder name holding
        /// an ampersand or a caret cannot start a second command (quick actions, first version). The
        /// folder never appears in the argument string at all (see TerminalArguments): WorkingDirectory
        /// alone places the new process there, which is what keeps a ";" (wt.exe's own tab separator)
        /// or a PowerShell quote character from ever reaching either program's own parser. Never
        /// elevated: ProcessStartInfo.UseShellExecute defaults false and nothing here sets Verb.</summary>
        private static void OpenTerminal(string folder)
        {
            string wt = QuickActionLibrary.FindOnPath("wt.exe");
            try
            {
                if (wt != null)
                {
                    Process.Start(new ProcessStartInfo(wt)
                    {
                        Arguments = QuickActionLibrary.TerminalArguments(haveWt: true),
                        WorkingDirectory = folder,
                        UseShellExecute = false
                    });
                    Log.Info("quick action 'open-terminal': started Windows Terminal in '" + folder + "'.");
                    return;
                }
                Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    Arguments = QuickActionLibrary.TerminalArguments(haveWt: false),
                    WorkingDirectory = folder,
                    UseShellExecute = false
                });
                Log.Info("quick action 'open-terminal': wt.exe not on PATH; started PowerShell in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'open-terminal'", ex); }
        }

        /// <summary>PowerShell 7 when it is on PATH, or else Windows PowerShell. Same rule as
        /// <see cref="OpenTerminal"/>: only the working directory carries the folder.</summary>
        private static void OpenPowerShell(string folder)
        {
            string program = QuickActionLibrary.FindOnPath("pwsh.exe") ?? "powershell.exe";
            try
            {
                Process.Start(new ProcessStartInfo(program)
                {
                    Arguments = QuickActionLibrary.TerminalArguments(haveWt: false),
                    WorkingDirectory = folder,
                    UseShellExecute = false
                });
                Log.Info("quick action 'open-powershell': started '" + program + "' in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'open-powershell'", ex); }
        }

        /// <summary>wsl.exe with no arguments opens the default distribution's shell in the current
        /// directory, which it translates itself, so no folder name reaches an argument here either.</summary>
        private static void OpenWsl(string folder)
        {
            string wsl = QuickActionLibrary.FindOnPath("wsl.exe");
            if (wsl == null)
            {
                Log.Info("quick action 'open-wsl': wsl.exe is not on PATH.");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(wsl) { WorkingDirectory = folder, UseShellExecute = false });
                Log.Info("quick action 'open-wsl': started WSL in '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'open-wsl'", ex); }
        }

        /// <summary>Starts a second copy of PowerPane in its existing pin mode, the same flow as the
        /// Explorer right-click command. That mode runs before the single-instance check and exits when
        /// its picker closes, and the running copy's folder watcher picks up the new pin. Running the
        /// picker in its own process also keeps it off this process's UI thread, which in inside mode
        /// shares Explorer's input queue while a modal choice is open.</summary>
        private static void PinFolder(string folder)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Log.ExePath())
                {
                    Arguments = QuickActionLibrary.PinArguments(folder),
                    UseShellExecute = false
                });
                Log.Info("quick action 'pin-folder': opened the group picker for '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'pin-folder'", ex); }
        }

        private static void OpenVsCode(string folder)
        {
            // FindCodeExe walks from "code"'s PATH entry (code.cmd, a batch file) to the real Code.exe
            // beside its install root, specifically so this can launch a real executable directly
            // through ProcessStartInfo rather than through code.cmd -- which would mean cmd.exe
            // parsing the argument string, metacharacters and all, no matter how the .cmd is invoked.
            string codeExe = QuickActionLibrary.FindCodeExe();
            if (codeExe == null)
            {
                Log.Info("quick action 'open-vscode': 'code' is not on PATH, or its PATH entry is not the expected code.cmd shim.");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(codeExe)
                {
                    Arguments = QuickActionLibrary.QuoteArgument(folder),
                    WorkingDirectory = folder,
                    UseShellExecute = false
                });
                Log.Info("quick action 'open-vscode': opened '" + folder + "'.");
            }
            catch (Exception ex) { Log.Error("quick action 'open-vscode'", ex); }
        }
    }
}
