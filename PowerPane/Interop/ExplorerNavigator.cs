using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using PowerPane.Services;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Interop
{
    /// <summary>How reading an Explorer selection went. Ok with no paths means nothing is selected.</summary>
    internal enum SelectionReadStatus { Ok, TooMany, Failed }

    /// <summary>How sending an Explorer window to a folder ended (#373). Missing means that the window is
    /// open and Explorer's own list does not contain it, which only two complete reads can show. Closed
    /// means that the window has gone, Refused that Explorer turned the navigation down, and Incomplete
    /// that the list could not be read well enough to say.</summary>
    internal enum NavigateOutcome { Done, Missing, Closed, Refused, Incomplete }

    /// <summary>Whether one entry of the list of Explorer windows settled which window it is.</summary>
    internal enum EntryVerdict { Read, Unreadable }

    /// <summary>One read of the list of Explorer windows (#373).</summary>
    internal struct ListRead
    {
        /// <summary>True when every entry was read and none was the target, so the target is not in the list.</summary>
        public bool Complete;
        public int Entries;
        public int Unreadable;
        /// <summary>Entries that gave no answer in time. Always 0 when the entries are read one after another.</summary>
        public int Unanswered;
        /// <summary>Why the number of entries could not be read, or null.</summary>
        public Exception CountError;
    }

    /// <summary>The Explorer window that a click is meant for, and how to ask about it. The answers can
    /// change between two reads, so they are not kept.</summary>
    internal sealed class ClickTarget
    {
        public long Hwnd;
        /// <summary>How many tabs the window has.</summary>
        public Func<int> CountTabs;
        /// <summary>The handle of the tab in front, or 0.</summary>
        public Func<long> ActiveTab;
        /// <summary>The tab handle of one of the list's shell windows, or 0.</summary>
        public Func<object, long> TabOf;
    }

    /// <summary>
    /// Drives a specific Explorer window from outside its process. It uses the Shell.Application
    /// automation object to find the ShellBrowserWindow whose top-level HWND matches the window the
    /// pane is embedded in, then navigates it in place, which is equivalent to the user clicking a
    /// folder in the native nav pane.
    ///
    /// Every call here is late bound through Type.InvokeMember rather than the C# dynamic keyword.
    /// The dynamic path routes COM calls through the DLR, which caches a wrapper against each runtime
    /// callable wrapper using Marshal.SetComObjectData, and that cache is invalidated by the explicit
    /// Marshal.ReleaseComObject calls this class needs to make. The two together threw
    /// "InvalidOperationException: Marshal.SetComObjectData failed" out of ComObject.ObjectToComObject,
    /// which is what silently dropped folder clicks and Recent updates. InvokeMember reaches IDispatch
    /// directly, so no such cache exists and releasing an object cannot poison a later call.
    /// </summary>
    internal static class ExplorerNavigator
    {
        /// <summary>Navigate on the navigation lane. Enumerating shell windows is cross-process COM
        /// that blocks for as long as Explorer is busy, and the UI thread shares Explorer's input queue
        /// in Inside mode, so this must never run there. When Explorer does not list the window, the
        /// folder opens in a new one (#373).</summary>
        public static void NavigateAsync(IntPtr topLevelHwnd, string path)
        {
            long clickedMs = NowMs();
            WorkQueue.PostNavigation("navigate-explorer", () => Fallback.After(Navigate(topLevelHwnd, path), topLevelHwnd, path, clickedMs));
        }

        private static readonly NewWindowFallback Fallback =
            new NewWindowFallback(OpenNewWindow, NowMs, line => Log.Event("navigate", line));

        /// <summary>Not Environment.TickCount, which turns negative after 24.9 days.</summary>
        private static long NowMs() { return Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000); }

        // 0x800700AA is ERROR_BUSY surfaced through COM: the window is mid-operation rather than wrong
        // or gone, so the call is worth making again once the shell has had a moment.
        private const int HResultResourceInUse = unchecked((int)0x800700AA);

        // How long a busy window, or a list without the window, gets before the next try.
        private const int RetryDelayMs = 250;

        /// <summary>Drive Navigate2, retrying once when the shell reports the window busy. Giving up on
        /// a busy window left the click doing nothing at all.</summary>
        private static void Navigate2WithRetry(object w, string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Call(w, "Navigate2", path);
                    return;
                }
                catch (Exception ex) when (attempt == 0 && IsBusy(ex))
                {
                    System.Threading.Thread.Sleep(RetryDelayMs);
                }
            }
        }

        private static bool IsBusy(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (System.Runtime.InteropServices.Marshal.GetHRForException(e) == HResultResourceInUse)
                    return true;
            return false;
        }

        /// <summary>Navigate the Explorer window identified by topLevelHwnd to path, in place.</summary>
        public static NavigateOutcome Navigate(IntPtr topLevelHwnd, string path)
        {
            long traced = PerfTrace.ShellCallBegin("ExplorerNavigate");
            var outcome = NavigateOutcome.Incomplete;
            try { outcome = NavigateCore(topLevelHwnd, path); return outcome; }
            finally { PerfTrace.ShellCallEnd("ExplorerNavigate", traced, outcome == NavigateOutcome.Done); }
        }

        private static NavigateOutcome NavigateCore(IntPtr topLevelHwnd, string path)
        {
            if (string.IsNullOrEmpty(path)) return NavigateOutcome.Refused;
            Log.Activity("explorer navigate to " + path);
            if (!CanNavigate(topLevelHwnd))
            {
                Log.Event("navigate", ClosedLine(topLevelHwnd, path));
                return NavigateOutcome.Closed;
            }

            object shell = null, windows = null, w = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null)
                {
                    Log.Event("navigate", "Shell.Application is not registered, so in-place navigation is unavailable.");
                    return NavigateOutcome.Incomplete;
                }
                shell = Activator.CreateInstance(shellType);
                windows = Call(shell, "Windows");
                var last = new ListRead();
                if (windows == null)
                {
                    LogIncomplete(last, path);
                    return NavigateOutcome.Incomplete;
                }

                var target = new ClickTarget
                {
                    Hwnd = topLevelHwnd.ToInt64(),
                    CountTabs = () => CountTabs(topLevelHwnd),
                    ActiveTab = () => ActiveTabHandle(topLevelHwnd),
                    TabOf = TabHwndOf
                };
                // One limit for all reads of this click, so a hung window cannot hold the lane for longer.
                var clock = Stopwatch.StartNew();
                // A failed lookup throws past this to the outer catch, so it never reads as a refusal.
                var found = FindWithRetry(
                    () => last = ReadForClick(windows, target, Lookup, () => WindowListLookup.BudgetMs - (int)clock.ElapsedMilliseconds, last, out w),
                    () => w != null,
                    () => System.Threading.Thread.Sleep(RetryDelayMs),
                    () => CanNavigate(topLevelHwnd));
                switch (found)
                {
                    case NavigateOutcome.Missing:
                        Log.Event("navigate", "no Explorer window matched hwnd " + topLevelHwnd.ToString("X") +
                            " in two complete reads (" + last.Entries + " entries).");
                        return found;
                    case NavigateOutcome.Closed:
                        Log.Event("navigate", ClosedLine(topLevelHwnd, path));
                        return found;
                    case NavigateOutcome.Incomplete:
                        LogIncomplete(last, path);
                        return found;
                }

                try
                {
                    Navigate2WithRetry(w, path);
                    return NavigateOutcome.Done;
                }
                catch (Exception ex)
                {
                    if (!CanNavigate(topLevelHwnd))
                    {
                        Log.Event("navigate", ClosedLine(topLevelHwnd, path), ex);
                        return NavigateOutcome.Closed;
                    }
                    Log.Event("navigate", "Navigate2 failed for '" + path + "'", ex);
                    return NavigateOutcome.Refused;
                }
            }
            catch (Exception ex)
            {
                Log.Event("navigate", "in-place navigation failed for '" + path + "'", ex);
                return NavigateOutcome.Incomplete;
            }
            finally
            {
                Release(w);
                Release(windows);
                Release(shell);
            }
        }

        private static string ClosedLine(IntPtr topLevelHwnd, string path)
        {
            return "window " + topLevelHwnd.ToString("X") + " closed before '" + path + "' could open in it.";
        }

        private static void LogIncomplete(ListRead read, string path)
        {
            string line = "the list of Explorer windows could not be read (" + (read.Unreadable + read.Unanswered) +
                " of " + read.Entries + " entries), so '" + path + "' was not opened in place.";
            if (read.CountError == null) Log.Event("navigate", line);
            else Log.Event("navigate", line, read.CountError);
        }

        private static bool CanNavigate(IntPtr topLevelHwnd)
        {
            bool isWindow = NM.IsWindow(topLevelHwnd);
            return CanNavigate(isWindow, isWindow ? NM.ClassOf(topLevelHwnd) : null);
        }

        /// <summary>True while the handle is still an Explorer window. The class matters because Windows
        /// gives the handle of a closed window to a new one, which may belong to any program.</summary>
        internal static bool CanNavigate(bool isWindow, string className)
        {
            return isWindow && (className == "CabinetWClass" || className == "ExploreWClass");
        }

        /// <summary>The most reads of the list for one click.</summary>
        private const int MaxListReads = 3;

        /// <summary>
        /// Reads the list of Explorer windows until the target is found or is proven missing. Done means
        /// found, not yet navigated. One read is not enough to call an open window missing, because a new
        /// window's pane can appear before Explorer lists the window. The last look at the handle is there
        /// because a closing window can leave the list first (#373).
        /// </summary>
        internal static NavigateOutcome FindWithRetry(Func<ListRead> read, Func<bool> matched, Action wait, Func<bool> canNavigate)
        {
            int completeReads = 0;
            for (int i = 0; i < MaxListReads; i++)
            {
                if (i > 0) wait();
                bool complete = read().Complete;
                if (matched()) return NavigateOutcome.Done;
                if (complete) completeReads++;
                if (IsProvenMissing(completeReads)) return canNavigate() ? NavigateOutcome.Missing : NavigateOutcome.Closed;
            }
            return NavigateOutcome.Incomplete;
        }

        internal static bool IsProvenMissing(int completeReadsWithoutTarget) { return completeReadsWithoutTarget >= 2; }

        // One for the whole app, because it caps the threads of all clicks together.
        private static readonly WindowListLookup Lookup =
            new WindowListLookup(ReadEntryAlone, WindowListLookup.MaxWaitingThreads, line => Log.Event("lookup", line));

        /// <summary>Reads one entry from a lookup thread. It makes its own list, because the lane's belongs
        /// to the lane's thread, and it releases everything on this thread, which ends next.</summary>
        private static EntryAnswer ReadEntryAlone(int index, long target, bool readTab)
        {
            var answer = new EntryAnswer { Index = index };
            object shell = null, windows = null, w = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                windows = Call(shell, "Windows");
                answer.Verdict = ReadEntry(windows, index, out w, out answer.Hwnd);
                if (readTab && answer.Hwnd == target) answer.Tab = TabHwndOf(w);
                return answer;
            }
            finally
            {
                Release(w);
                Release(windows);
                Release(shell);
            }
        }

        /// <summary>
        /// One read of the list for a click. The entries are asked on their own threads, so a hung window
        /// keeps only its own entry waiting (#377). The entry they name is then read again on this thread,
        /// because its shell window cannot leave the thread that read it, and because the list can have
        /// moved since. <paramref name="window"/> is that entry's shell window, which the caller releases,
        /// or null.
        ///
        /// When the entry is no longer the one that answered, the list is read once more, and after that the
        /// read counts as incomplete: the window is there, so it must not look missing. With no time left
        /// nothing is asked, and the counts of the read before this one are kept for the log.
        /// </summary>
        internal static ListRead ReadForClick(object windows, ClickTarget target, WindowListLookup lookup, Func<int> remainingMs, ListRead last, out object window)
        {
            window = null;
            var read = last;
            read.Complete = false;
            for (int look = 0; look < 2; look++)
            {
                if (remainingMs() <= 0) return read;
                read = new ListRead();
                int count, countAfter;
                if (!TryCount(windows, out count, out read.CountError)) return read;

                int tabs = target.CountTabs();
                long active = 0;
                EntryAnswer chosen;
                read = lookup.Run(count, target.Hwnd, tabs, () => active = target.ActiveTab(), remainingMs(), out chosen);
                if (chosen.Hwnd == 0)
                {
                    // A count that changed hides an entry that was skipped. See ReadMatches.
                    Exception ignored;
                    read.Complete = read.Complete && TryCount(windows, out countAfter, out ignored) && countAfter == count;
                    return read;
                }
                window = Confirm(windows, count, chosen, tabs > 1, active != 0 && chosen.Tab == active, target);
                if (window != null) return read;
                // For the log: one entry failed. The others were not waited for, which says nothing.
                read.Unreadable = 1;
                read.Unanswered = 0;
            }
            return read;
        }

        /// <summary>The shell window of the entry a lookup thread chose, or null when the entry is not that
        /// window or tab any more, or the tab is not in front any more. The count comes first: after a
        /// change the index can name a hung window, and reading that one would hold the lane.</summary>
        private static object Confirm(object windows, int count, EntryAnswer chosen, bool severalTabs, bool chosenAsActive, ClickTarget target)
        {
            int countNow;
            Exception ignored;
            if (!TryCount(windows, out countNow, out ignored) || countNow != count) return null;
            object w = null;
            bool same = false;
            try
            {
                long hwnd;
                ReadEntry(windows, chosen.Index, out w, out hwnd);
                same = hwnd == chosen.Hwnd && (!severalTabs || target.TabOf(w) == chosen.Tab) &&
                    (!chosenAsActive || target.ActiveTab() == chosen.Tab);
                return same ? w : null;
            }
            finally { if (!same) Release(w); }
        }

        /// <summary>The folder currently shown in the Explorer window with this top-level HWND, or null.</summary>
        public static string GetCurrentPath(IntPtr topLevelHwnd)
        {
            long traced = PerfTrace.ShellCallBegin("ExplorerCurrentPath");
            string path = null;
            try { path = GetCurrentPathCore(topLevelHwnd); return path; }
            finally { PerfTrace.ShellCallEnd("ExplorerCurrentPath", traced, path != null); }
        }

        private static string GetCurrentPathCore(IntPtr topLevelHwnd)
        {
            object shell = null, windows = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;
                shell = Activator.CreateInstance(shellType);
                windows = Call(shell, "Windows");
                if (windows == null) return null;

                object w = null;
                try
                {
                    w = FindActiveTab(windows, topLevelHwnd);
                    return w == null ? null : PathOf(w);
                }
                finally { Release(w); }
            }
            catch (Exception ex) { Log.Error("GetCurrentPath failed", ex); return null; }
            finally
            {
                Release(windows);
                Release(shell);
            }
        }

        /// <summary>More items than this is refused rather than read, because each one costs two
        /// cross-process calls, and a quietly shortened list would act on the wrong set of files.</summary>
        internal const int MaxSelectedItems = 1000;

        /// <summary>Reads the items selected in the active tab of this Explorer window into
        /// <paramref name="paths"/>, in the view's order (#191). Cross-process COM, so a caller is
        /// already off the UI thread. It runs only when a row is clicked, never to keep the pane up to
        /// date: watching a selection cheaply is unsolved, and polling would undo the performance work.
        ///
        /// A failed read is its own answer, and never an empty list. A custom command falls back to the
        /// folder when nothing is selected, so reading a failure as "nothing selected" would point a
        /// command meant for one file at the whole folder. A selected item with no place on disk fails
        /// the read for the same reason: acting on the rest would be a set the user did not choose.</summary>
        public static SelectionReadStatus GetSelectedPaths(IntPtr topLevelHwnd, out List<string> paths)
        {
            long traced = PerfTrace.ShellCallBegin("ExplorerSelection");
            var status = SelectionReadStatus.Failed;
            try { status = GetSelectedPathsCore(topLevelHwnd, out paths); return status; }
            finally { PerfTrace.ShellCallEnd("ExplorerSelection", traced, status == SelectionReadStatus.Ok); }
        }

        private static SelectionReadStatus GetSelectedPathsCore(IntPtr topLevelHwnd, out List<string> paths)
        {
            paths = new List<string>();
            object shell = null, windows = null, w = null, doc = null, items = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return SelectionReadStatus.Failed;
                shell = Activator.CreateInstance(shellType);
                windows = Call(shell, "Windows");
                if (windows == null) return SelectionReadStatus.Failed;
                w = FindActiveTab(windows, topLevelHwnd);
                doc = Get(w, "Document");
                items = Call(doc, "SelectedItems");
                if (items == null) return SelectionReadStatus.Failed;

                int count = ToInt(Get(items, "Count"));
                if (count > MaxSelectedItems) return SelectionReadStatus.TooMany;
                for (int i = 0; i < count; i++)
                {
                    object item = null;
                    try
                    {
                        item = Call(items, "Item", i);
                        var p = Get(item, "Path") as string;
                        if (!IsFileSystemPath(p))
                        {
                            paths.Clear();
                            return SelectionReadStatus.Failed;
                        }
                        paths.Add(p);
                    }
                    finally { Release(item); }
                }
                return SelectionReadStatus.Ok;
            }
            catch (Exception ex)
            {
                Log.Error("GetSelectedPaths failed", ex);
                paths.Clear();
                return SelectionReadStatus.Failed;
            }
            finally
            {
                Release(items);
                Release(doc);
                Release(w);
                Release(windows);
                Release(shell);
            }
        }

        /// <summary>False for a shell item with no place on disk, such as a Control Panel entry, whose
        /// "path" is a "::{GUID}" parsing name. No program could do anything with that.</summary>
        internal static bool IsFileSystemPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            return path.Length >= 3 && path[1] == ':' && path[2] == '\\' && char.IsLetter(path[0]);
        }

        /// <summary>
        /// The shell window for the tab in front of the Explorer window with this top-level HWND, or
        /// null. The caller releases it.
        ///
        /// Shell.Application.Windows() lists one entry per Windows 11 tab, and every tab reports the
        /// top-level CabinetWClass handle as its HWND, so taking the first match drove the oldest tab
        /// whichever tab was in front (prisant-labs/windows-explorer-powerpane#35). Each tab's own
        /// ShellTabWindowClass handle comes from its IShellBrowser, and ActiveTabHandle says which of
        /// those windows is the tab in front. A window with at most one tab, which is every Windows 10
        /// window and most Windows 11 windows, stops at the first match instead of reading the rest of the list,
        /// because reading every entry costs two cross-process calls per Explorer tab on the desktop
        /// (prisant-labs/windows-explorer-powerpane#40). The tab in front is read again after the list,
        /// because the list can take long enough for the user to switch tabs
        /// (prisant-labs/windows-explorer-powerpane#72). The one-tab shortcut can still miss a tab
        /// opened while the list is read; the next click or Recent sample sees it.
        ///
        /// This reads one entry after another, so it waits for as long as an Explorer window before the
        /// target is hung. The Recent query and the quick actions use it. A folder click uses ReadForClick,
        /// which does not wait like that (#377).
        /// </summary>
        private static object FindActiveTab(object windows, IntPtr topLevelHwnd)
        {
            long target = topLevelHwnd.ToInt64();
            var matches = new List<object>();
            try
            {
                IntPtr firstTab = NM.FindWindowEx(topLevelHwnd, IntPtr.Zero, "ShellTabWindowClass", null);
                long secondTab = firstTab == IntPtr.Zero ? 0
                    : NM.FindWindowEx(topLevelHwnd, firstTab, "ShellTabWindowClass", null).ToInt64();
                bool firstMatchWins = HasAtMostOneTab(secondTab);
                var read = ReadMatches(windows, target, firstMatchWins, matches);
                // The callers log a list that cannot be counted.
                if (read.CountError != null) ExceptionDispatchInfo.Capture(read.CountError).Throw();
                if (matches.Count == 0) return null;

                int pick = 0;
                if (matches.Count > 1)
                {
                    long active = ActiveTabHandle(topLevelHwnd);
                    var tabs = new long[matches.Count];
                    for (int i = 0; i < tabs.Length; i++) tabs[i] = TabHwndOf(matches[i]);
                    pick = PickActiveTab(tabs, active);
                }
                var chosen = matches[pick];
                matches[pick] = null;   // handed to the caller, so the finally block must not release it
                return chosen;
            }
            finally
            {
                foreach (var m in matches) Release(m);
            }
        }

        /// <summary>
        /// Reads the list one entry after another and adds every entry of the target window to
        /// <paramref name="matches"/>. The caller releases those; all others are released here.
        ///
        /// Complete is what lets a caller say that a window is not in the list, so anything that could have
        /// hidden it clears the flag: a count or an entry that could not be read, or a count that changed
        /// meanwhile, because a window closing mid-read shifts the list and an entry is then skipped without
        /// any error. A read that found the target leaves Complete false and does not count again, since
        /// nobody asks then (#373).
        /// </summary>
        internal static ListRead ReadMatches(object windows, long target, bool firstMatchWins, List<object> matches)
        {
            var read = new ListRead();
            int count, countAfter;
            if (!TryCount(windows, out count, out read.CountError)) return read;
            read.Entries = count;
            for (int i = 0; i < count; i++)
            {
                object w;
                long hwnd;
                if (ReadEntry(windows, i, out w, out hwnd) == EntryVerdict.Unreadable) read.Unreadable++;
                if (hwnd != 0 && hwnd == target)
                {
                    matches.Add(w);
                    if (firstMatchWins) return read;
                }
                else Release(w);
            }
            Exception ignored;
            read.Complete = matches.Count == 0 && read.Unreadable == 0 &&
                TryCount(windows, out countAfter, out ignored) && countAfter == count;
            return read;
        }

        /// <summary>False when the list does not give its number of entries, which is not the same as an
        /// empty list.</summary>
        private static bool TryCount(object windows, out int count, out Exception error)
        {
            count = 0;
            error = null;
            try
            {
                object value = Get(windows, "Count");
                if (value == null) return false;
                count = Convert.ToInt32(value);
                return true;
            }
            catch (Exception ex) { error = ex; return false; }
        }

        /// <summary>Reads one entry: its shell window, which the caller releases whatever the verdict, and
        /// its window handle, or 0. Handle 0 is unreadable because Explorer lists a window before it has
        /// set the handle.</summary>
        internal static EntryVerdict ReadEntry(object windows, int index, out object window, out long hwnd)
        {
            window = null;
            hwnd = 0;
            try { window = Call(windows, "Item", index); }
            catch { return EntryVerdict.Unreadable; }
            if (window == null) return EntryVerdict.Unreadable;
            try { hwnd = Convert.ToInt64(Get(window, "HWND")); }
            catch (Exception ex) { return SettlesEntry(ex) ? EntryVerdict.Read : EntryVerdict.Unreadable; }
            return hwnd != 0 ? EntryVerdict.Read : EntryVerdict.Unreadable;
        }

        // Errors from reading HWND that still say the entry is not the target. The first two mean that it
        // has no such member, as an Internet Explorer frame does not. The others mean that its program is
        // gone, and the target window is alive.
        private static readonly int[] SettlingErrors =
        {
            unchecked((int)0x80020003),   // DISP_E_MEMBERNOTFOUND
            unchecked((int)0x80020006),   // DISP_E_UNKNOWNNAME
            unchecked((int)0x800706BA),   // RPC_S_SERVER_UNAVAILABLE
            unchecked((int)0x80010108),   // RPC_E_DISCONNECTED
            unchecked((int)0x80010007),   // RPC_E_SERVER_DIED
            unchecked((int)0x80010012),   // RPC_E_SERVER_DIED_DNE
            unchecked((int)0x800401FD),   // CO_E_OBJNOTCONNECTED
        };

        /// <summary>True when this error from an entry's HWND settles that the entry is not the target.
        /// Without it, one permanently odd entry would keep every read incomplete. It is for HWND only:
        /// from Item or Count the same errors mean that the list itself has gone. Walks the inner
        /// exceptions, because a late-bound call wraps the COM error.</summary>
        internal static bool SettlesEntry(Exception hwndError)
        {
            for (var e = hwndError; e != null; e = e.InnerException)
                if (e is MissingMemberException || Array.IndexOf(SettlingErrors, e.HResult) >= 0)
                    return true;
            return false;
        }

        /// <summary>More tab windows than this are not read. It only bounds the walk; no real window
        /// comes near it.</summary>
        private const int MaxTabsRead = 256;

        /// <summary>How many tabs this Explorer window has. Window handles only, so it never waits.</summary>
        private static int CountTabs(IntPtr topLevelHwnd)
        {
            int count = 0;
            IntPtr tab = IntPtr.Zero;
            while (count < MaxTabsRead && (tab = NM.FindWindowEx(topLevelHwnd, tab, "ShellTabWindowClass", null)) != IntPtr.Zero) count++;
            return count;
        }

        private static int _titleFallbackLogged;

        /// <summary>
        /// The ShellTabWindowClass handle of the tab in front of this Explorer window, or 0 when the
        /// window has none.
        ///
        /// #35 took the topmost ShellTabWindowClass child, but Explorer does not always keep the active
        /// tab on top: a live two-tab window had the background tab first in z-order, with the same
        /// rectangle, styles and visibility as the active one, so clicks went to the background tab
        /// (prisant-labs/windows-explorer-powerpane#349). Explorer names the active tab first in the
        /// window title, as in "Reports and 1 more tab - File Explorer", and each tab window's text is
        /// its tab's name, so the name the title starts with picks the tab. When no name matches, or the
        /// title starts with more than one, the topmost child is used as before, and the first such
        /// fallback is logged.
        /// </summary>
        private static long ActiveTabHandle(IntPtr topLevelHwnd)
        {
            bool fellBack;
            long handle = FrontTabHandle(topLevelHwnd, out fellBack);
            if (fellBack && System.Threading.Interlocked.Exchange(ref _titleFallbackLogged, 1) == 0)
                Log.Event("navigate", "the title of Explorer window " + topLevelHwnd.ToString("X") +
                    " names none of its tabs uniquely, so the tab on top was taken as " +
                    "the active one. Logged once per session.");
            return handle;
        }

        /// <summary>
        /// The same answer as ActiveTabHandle, from window handles and window text only: no COM and no
        /// logging, so the layout code can call it. TreeShown read the first child as the front tab and
        /// had the same flaw as #35 (prisant-labs/windows-explorer-powerpane#357). fellBack is true when
        /// several tabs exist and the title named none of them uniquely.
        /// </summary>
        internal static long FrontTabHandle(IntPtr topLevelHwnd, out bool fellBack)
        {
            fellBack = false;
            var handles = new List<long>();
            var names = new List<string>();
            IntPtr tab = IntPtr.Zero;
            while (handles.Count < MaxTabsRead &&
                   (tab = NM.FindWindowEx(topLevelHwnd, tab, "ShellTabWindowClass", null)) != IntPtr.Zero)
            {
                handles.Add(tab.ToInt64());
                // One tab needs no name, so the common window reads no window text.
                names.Add(handles.Count == 1 ? null : NM.TextOf(tab));
            }
            if (handles.Count == 0) return 0;
            if (handles.Count == 1) return handles[0];
            names[0] = NM.TextOf(new IntPtr(handles[0]));
            return ChooseFrontTab(handles, names, NM.TextOf(topLevelHwnd), out fellBack);
        }

        /// <summary>The front tab among several, given each tab's handle and name in z-order and the
        /// window title: the tab the title names, or the topmost one when the title names none or more
        /// than one (fellBack is then true). 0 for an empty list, the only handle for a single tab.</summary>
        internal static long ChooseFrontTab(IList<long> handles, IList<string> names, string windowTitle, out bool fellBack)
        {
            fellBack = false;
            if (handles == null || handles.Count == 0) return 0;
            if (handles.Count == 1) return handles[0];
            int pick = PickTabByTitle(windowTitle, names);
            if (pick >= 0 && pick < handles.Count) return handles[pick];
            fellBack = true;
            return handles[0];
        }

        /// <summary>Which tab the window title names as active: the index of the one tab name the title
        /// starts with. Returns -1 when no name matches, or when the title starts with two or more names,
        /// such as "Reports" and "Reports Archive". The longer name is not proof: with tabs "Reports"
        /// and "Reports and", the title "Reports and 1 more tab" starts with both while "Reports" is
        /// the active one, and the title's wording after the name varies by language, so it cannot
        /// settle which name ends where. The caller then falls back to the tab on top, which is right
        /// most of the time. The match is ordinal and case-sensitive, because Explorer copies the
        /// name into the title unchanged.</summary>
        internal static int PickTabByTitle(string windowTitle, IList<string> tabNames)
        {
            if (string.IsNullOrEmpty(windowTitle) || tabNames == null) return -1;
            int found = -1;
            for (int i = 0; i < tabNames.Count; i++)
            {
                string name = tabNames[i];
                if (string.IsNullOrEmpty(name) || !windowTitle.StartsWith(name, StringComparison.Ordinal)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        /// <summary>True when the Explorer window has no second ShellTabWindowClass child, so the first
        /// shell window matching its HWND is the only one and the rest of the list need not be read.</summary>
        internal static bool HasAtMostOneTab(long secondTab) { return secondTab == 0; }

        /// <summary>Which of the shell windows sharing one top-level HWND to drive, given each one's
        /// tab handle (0 where the lookup failed) and the active tab's handle (0 when unknown). Falls
        /// back to the first, which is what every build before #35 did, so a failed lookup is never
        /// worse than before. Returns -1 only for an empty list.</summary>
        internal static int PickActiveTab(IList<long> tabHandles, long activeTab)
        {
            if (tabHandles == null || tabHandles.Count == 0) return -1;
            if (activeTab != 0)
                for (int i = 0; i < tabHandles.Count; i++)
                    if (tabHandles[i] == activeTab) return i;
            return 0;
        }

        /// <summary>The ShellTabWindowClass handle of one tab's shell window, or 0. This is the
        /// documented route from a shell window to its browser: QueryService for the top-level
        /// browser, then IOleWindow.GetWindow, which IShellBrowser inherits. Both interfaces marshal
        /// across processes, so this works from PowerPane even though the tab lives in Explorer.</summary>
        private static long TabHwndOf(object w)
        {
            object browser = null;
            try
            {
                var sp = w as IOleServiceProvider;
                if (sp == null) return 0;
                Guid sid = SidSTopLevelBrowser, iid = IidIShellBrowser;
                if (sp.QueryService(ref sid, ref iid, out browser) != 0) return 0;
                var sb = browser as IShellBrowser;
                if (sb == null) return 0;
                IntPtr hwnd;
                return sb.GetWindow(out hwnd) == 0 ? hwnd.ToInt64() : 0;
            }
            catch { return 0; }
            finally { Release(browser); }
        }

        private static readonly Guid SidSTopLevelBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
        private static readonly Guid IidIShellBrowser = new Guid("000214E2-0000-0000-C000-000000000046");

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOleServiceProvider
        {
            [PreserveSig]
            int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
        }

        // Only the first vtable slot is declared. GetWindow comes from IOleWindow, which IShellBrowser
        // extends, and nothing here calls the later methods.
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            [PreserveSig]
            int GetWindow(out IntPtr phwnd);
        }

        /// <summary>Read the folder path from a shell window, preferring the folder object and falling
        /// back to the location URL for shells that return nothing from the first route.</summary>
        private static string PathOf(object w)
        {
            object doc = null, folder = null, self = null;
            try
            {
                doc = Get(w, "Document");
                if (doc != null)
                {
                    folder = Get(doc, "Folder");
                    if (folder != null)
                    {
                        self = Get(folder, "Self");
                        if (self != null)
                        {
                            var p = Get(self, "Path") as string;
                            if (!string.IsNullOrEmpty(p)) return p;
                        }
                    }
                }
            }
            catch { }
            finally { Release(self); Release(folder); Release(doc); }

            try
            {
                var url = Get(w, "LocationURL") as string;   // e.g. file:///C:/Demo/Projects
                if (!string.IsNullOrEmpty(url))
                {
                    var u = new Uri(url);
                    if (u.IsFile) return u.LocalPath;
                }
            }
            catch { }
            return null;
        }

        /// <summary>Open a folder in a brand new Explorer window (used by "Open in new window"). False when
        /// explorer.exe could not be started.</summary>
        public static bool OpenNewWindow(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                Log.Event("navigate", "opening '" + path + "' in a new window failed", ex);
                return false;
            }
        }

        /// <summary><see cref="OpenNewWindow"/> on the navigation lane, for a click on the UI thread:
        /// starting explorer.exe is process work (#379).</summary>
        public static void OpenNewWindowAsync(string path)
        {
            WorkQueue.PostNavigation("open-window", () => OpenNewWindow(path));
        }

        // ---- late-bound COM helpers -----------------------------------------

        private const BindingFlags CallFlags = BindingFlags.InvokeMethod;
        private const BindingFlags GetFlags = BindingFlags.GetProperty;

        private static object Call(object target, string member, params object[] args)
        {
            if (target == null) return null;
            return target.GetType().InvokeMember(member, CallFlags, null, target, args);
        }

        private static object Get(object target, string member)
        {
            if (target == null) return null;
            return target.GetType().InvokeMember(member, GetFlags, null, target, null);
        }

        private static int ToInt(object v)
        {
            try { return v == null ? 0 : Convert.ToInt32(v); }
            catch { return 0; }
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            catch { }
        }
    }
}
