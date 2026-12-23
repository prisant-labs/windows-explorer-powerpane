using System;
using System.Windows.Threading;
using PowerPane.Interop;
using PowerPane.Services;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Records the folder of whatever Explorer window the user is browsing, so Recent reflects real
    /// usage and not only folders opened through PowerPane. It reacts to window activation and runs a
    /// slow safety poll. There is deliberately no NAMECHANGE hook: that event fires for nearly every
    /// control text change on the desktop, and answering each one with a cross-process Shell COM
    /// enumeration stalled the input queue the UI thread shares with Explorer. The COM query itself
    /// runs on a background lane of its own, never on the UI thread. It has no time limit, and on the
    /// general lane everything else there waited for it (#374).
    /// </summary>
    internal sealed class RecentTracker : IDisposable
    {
        private WinEventHook _fg;
        private DispatcherTimer _poll;
        private volatile bool _busy;    // one COM query in flight at a time
        private IntPtr _lastHwnd;
        private string _lastPath;
        private volatile bool _askAgain;    // the last answer was overtaken by a move

        /// <summary>How the app sends the query to its lane (#374). A field, so a test can see where the job
        /// runs.</summary>
        internal static readonly Action<Action> DefaultPost = a => WorkQueue.PostExplorerQuery("recent-query", a);

        private readonly Action<Action> _post;
        private readonly Func<IntPtr, string> _readPath;
        private readonly Action<string> _record;
        private readonly Action<string, Exception> _onError;

        public RecentTracker()
            : this(DefaultPost, ExplorerNavigator.GetCurrentPath, path => App.Recents?.RecordNavigation(path), Log.Error)
        {
        }

        internal RecentTracker(Action<Action> post, Func<IntPtr, string> readPath, Action<string> record,
            Action<string, Exception> onError)
        {
            _post = post;
            _readPath = readPath;
            _record = record;
            _onError = onError;
        }

        /// <summary>Whether a query is in flight, for tests.</summary>
        internal bool Busy { get { return _busy; } }

        /// <summary>Whether the next poll tick queries whatever ShouldQuery says, for tests.</summary>
        internal bool AskAgain { get { return _askAgain; } }

        public void Start()
        {
            _fg = new WinEventHook(NM.EVENT_SYSTEM_FOREGROUND, NM.EVENT_SYSTEM_FOREGROUND);
            _fg.Event += OnEvt; _fg.Install();

            // In-window navigations do not change the foreground window, so a light poll of the
            // foreground Explorer window catches those. RecordNavigation already skips repeats.
            _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
            _poll.Tick += (s, e) => Track(NM.GetForegroundWindow(), fromPoll: true);
            _poll.Start();

            Track(NM.GetForegroundWindow(), fromPoll: false); // record whatever is already in front
        }

        private void OnEvt(uint evt, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
            NoteApp(hwnd);
            Track(hwnd, fromPoll: false);
        }

        // Which program was just switched to. Reading the path is a pair of handle calls, so it happens
        // inline; deciding whether it belongs on the list, and writing the file, happens on the worker.
        private void NoteApp(IntPtr hwnd)
        {
            if (App.RecentApps == null) return;
            if (hwnd == _lastAppHwnd) return;
            _lastAppHwnd = hwnd;
            try
            {
                var exe = NM.ExePathOf(hwnd);
                if (string.IsNullOrEmpty(exe)) return;
                WorkQueue.Post("record-front-app", () =>
                {
                    try { App.RecentApps.RecordRunning(exe); }
                    catch (Exception ex) { Log.Error("note the app in front", ex); }
                });
            }
            catch (Exception ex) { Log.Error("read the app in front", ex); }
        }

        private IntPtr _lastAppHwnd;

        // What the window looked like at the last COM query: which window, which tab was in front, and
        // its title. All three are plain Win32 reads, with no cross-process COM.
        private IntPtr _queriedHwnd;
        private long _queriedTab;
        private string _queriedTitle;
        private int _queriedTick;
        internal const int RefreshMs = 30000;

        private void Track(IntPtr hwnd, bool fromPoll)
        {
            if (hwnd == IntPtr.Zero || _busy) return;
            var c = NM.ClassOf(hwnd);
            if (c != "CabinetWClass" && c != "ExploreWClass") return;

            // A poll tick whose window, front tab, and title all match the last query skips the COM
            // query, which walks every shell window inside Explorer's process. Nearly every tick used to
            // find the same folder as the one before (prisant-labs/windows-explorer-powerpane#39).
            long tab = NM.FindWindowEx(hwnd, IntPtr.Zero, "ShellTabWindowClass", null).ToInt64();
            string title = NM.TextOf(hwnd);
            int now = Environment.TickCount;
            if (fromPoll && !PollDue(hwnd == _queriedHwnd, tab == _queriedTab,
                    string.Equals(title, _queriedTitle, StringComparison.Ordinal), unchecked(now - _queriedTick)))
                return;
            _queriedHwnd = hwnd;
            _queriedTab = tab;
            _queriedTitle = title;
            _queriedTick = now;
            BeginQuery(hwnd);
        }

        /// <summary>Asks Explorer for the window's folder on the query lane, and records the answer. Split
        /// from Track so a test can run it without a window.</summary>
        internal void BeginQuery(IntPtr hwnd)
        {
            // Taken before the job waits for Explorer, so a move reported while it waits shows.
            object token = WindowFolderHistory.Token(hwnd);
            _busy = true;
            // Cleared before the query goes out, so only this query's own answer can set it again.
            _askAgain = false;
            _post(() =>
            {
                try
                {
                    var path = _readPath(hwnd);
                    if (string.IsNullOrEmpty(path)) return;
                    // The window moved while Explorer was answering, so the answer names a folder it has
                    // left. Recording it would put that folder on top of Recent, and would make it the
                    // newest in the history Copy path reads (#374). The next poll tick asks again.
                    object now;
                    if (!WindowFolderHistory.RecordIfUnchanged(hwnd, path, token, out now))
                    {
                        _askAgain = true;
                        return;
                    }
                    if (hwnd == _lastHwnd && string.Equals(path, _lastPath, StringComparison.OrdinalIgnoreCase))
                        return;
                    _lastHwnd = hwnd;
                    _lastPath = path;
                    _record(path);
                }
                catch (Exception ex) { _onError("recent track", ex); }
                finally { _busy = false; }
            });
        }

        /// <summary>Whether this poll tick queries. A dropped answer asks again even when nothing visible
        /// has changed (#374), and otherwise ShouldQuery decides. Not static, so a test sees it read the
        /// flag that the query job sets.</summary>
        internal bool PollDue(bool sameWindow, bool sameTab, bool sameTitle, int msSinceLastQuery)
        {
            return _askAgain || ShouldQuery(sameWindow, sameTab, sameTitle, msSinceLastQuery);
        }

        /// <summary>Whether what a poll tick sees calls for the COM query. Any change to the window, its
        /// front tab, or its title queries at once. Otherwise the query still runs every RefreshMs, which
        /// catches a move between two folders with the same name, since the title shows only the folder's
        /// name. Activation events never ask: they always query.</summary>
        internal static bool ShouldQuery(bool sameWindow, bool sameTab, bool sameTitle, int msSinceLastQuery)
        {
            if (!sameWindow || !sameTab || !sameTitle) return true;
            return msSinceLastQuery < 0 || msSinceLastQuery >= RefreshMs;
        }

        public void Dispose()
        {
            try { _poll?.Stop(); } catch { }
            try { _fg?.Dispose(); } catch { }
        }
    }
}
