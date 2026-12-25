using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PowerPane.Interop;
using PowerPane.Services;
using PowerPane.UI;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Owns the embedded sidebar for a single Explorer window. It reparents a WPF HwndSource as a
    /// child of the CabinetWClass window and shifts Explorer's content hosts (one ShellTabWindowClass
    /// per tab) to the right by the sidebar width. Layout is reapplied whenever Explorer relays out,
    /// because Explorer restores its content hosts to full width on every resize.
    /// </summary>
    internal sealed class ExplorerWindow : IDisposable
    {
        private const string TabClass = "ShellTabWindowClass";
        private const string ToolbarClass = "Microsoft.UI.Content.DesktopChildSiteBridge"; // Windows 11

        private readonly IntPtr _cabinet;
        private readonly Action<string> _navOverride;
        private IntPtr _contentHost;      // the host found at attach; only the fallback layout relies on it
        private bool _tabbed;             // true when the content lives in ShellTabWindowClass children
        private HwndSource _host;
        private IntPtr _hostHandle; // cached so the background enforcer never touches WPF objects
        private SidebarControl _sidebar;
        private volatile int _width;
        private volatile int _contentTop;
        private volatile bool _applying;
        private volatile bool _disposed;
        private volatile bool _collapsed;
        private volatile bool _ready;     // false until the window is presented and its toolbar laid out
        private int _attachTick;          // tick recorded at attach
        private bool _seenVisible;        // true once a pass found the cabinet visible
        private int _firstVisibleTick;    // tick of that first visible pass, where the readiness grace starts (#356)
        // Where the two times of the "pane shown" line start (#378), as Stopwatch stamps, 0 for not seen.
        // Only that line reads them, so neither changes when the pane appears.
        private long _shownStamp;         // when Windows raised the cabinet's latest show event
        private long _buildStamp;         // when TryAttach began building the pane
        public Action OnFirstShown;       // watcher hooks this to run a brief hold-burst when the strip first shows
        private const int CollapsedPx = 36;
        private int _logCount;

        private int EffWidth() { return _collapsed ? CollapsedPx : _width; }

        public void ToggleCollapsed()
        {
            _collapsed = !_collapsed;
            _sidebar?.SetCollapsed(_collapsed);
            ApplyLayout();
        }

        /// <summary>Windows raised a show event for this window, at this Stopwatch stamp. A later one
        /// replaces it, because a window is shown again only after it was hidden.</summary>
        public void NoteShown(long stamp) { _shownStamp = stamp; }

        public IntPtr Cabinet { get { return _cabinet; } }
        public bool Attached { get { return _host != null; } }

        /// <summary>True when hwnd is one of this window's content hosts, including a tab opened after
        /// attach. The watcher asks only about children of this cabinet, so the class lookup stays off
        /// the hot path of system-wide location events.</summary>
        public bool IsContentHost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (hwnd == _contentHost) return true;
            return _tabbed && NM.GetParent(hwnd) == _cabinet && NM.ClassOf(hwnd) == TabClass;
        }

        /// <summary>
        /// Walk this window's content hosts: pass IntPtr.Zero for the first, then the previous host.
        /// Windows 11 gives every Explorer tab its own ShellTabWindowClass child. All of them stay
        /// visible, with the active tab on top, so shifting only the one found at attach left every
        /// other tab at full width, over or under the pane (lso2/QuickPane#3, prisant-labs/windows-explorer-powerpane#4).
        /// The tabs are walked live on every pass because they open and close while the window lives;
        /// a cached handle also stopped all layout once the tab it named was closed. FindWindowEx
        /// allocates nothing, so the enforcer thread can walk at its burst rate. If a tab closes
        /// mid-walk, FindWindowEx returns zero, the walk ends early, and the next pass catches up.
        /// </summary>
        private IntPtr NextContentHost(IntPtr after)
        {
            if (_tabbed) return NM.FindWindowEx(_cabinet, after, TabClass, null);
            return after == IntPtr.Zero && NM.IsWindow(_contentHost) ? _contentHost : IntPtr.Zero;
        }

        public ExplorerWindow(IntPtr cabinet, Action<string> navigate = null)
        {
            _cabinet = cabinet;
            _navOverride = navigate; // null -> drive a real Explorer window; set -> e.g. a file dialog
            _width = ClampWidth(App.Settings != null ? App.Settings.Current.SidebarWidthPx : 220);
        }

        public bool TryAttach()
        {
            if (_disposed || _host != null) return _host != null;
            if (!NM.IsWindow(_cabinet)) return false;

            _contentHost = FindContentHost(_cabinet);
            if (_contentHost == IntPtr.Zero) return false; // children not ready yet, caller retries
            _tabbed = NM.ClassOf(_contentHost) == TabClass;
            // Not _attachTick, which is set once the pane is built: the build is part of the wait.
            _buildStamp = Stopwatch.GetTimestamp();

            try
            {
                _sidebar = new SidebarControl();
                _sidebar.HostWindow = _cabinet;   // set before Attach, which is what builds the sections
                _sidebar.Attach(NavigateInThisWindow);
                _sidebar.TitleToggle = ToggleCollapsed;

                NM.RECT client;
                NM.GetClientRect(_cabinet, out client);
                _contentTop = MeasureContentTop(client);

                var p = new HwndSourceParameters("PowerPaneSidebar")
                {
                    ParentWindow = _cabinet,
                    WindowStyle = unchecked((int)(NM.WS_CHILD | NM.WS_CLIPSIBLINGS | NM.WS_CLIPCHILDREN)),
                    ExtendedWindowStyle = unchecked((int)NM.WS_EX_NOACTIVATE),
                    PositionX = 0,
                    PositionY = _contentTop,
                    Width = _width,
                    Height = Math.Max(0, client.Height - _contentTop)
                };
                _host = new HwndSource(p);
                _hostHandle = _host.Handle;
                _host.RootVisual = _sidebar;
                // Clear the child HWND to an opaque theme color, so even before the WPF visual tree
                // paints there is a solid strip. This both removes any see-through and acts as a
                // diagnostic: a blank colored strip would mean the HWND presents but the tree does not.
                bool dark = App.Theme != null && App.Theme.IsDark;
                _host.CompositionTarget.BackgroundColor = dark
                    ? Color.FromRgb(0x20, 0x20, 0x20)
                    : Color.FromRgb(0xF3, 0xF3, 0xF3);

                // Created hidden. ApplyLayout reveals the strip only once the window is presented and its
                // toolbar has laid out, so it never flashes blank or sits over the toolbar during load.
                _attachTick = Environment.TickCount;
                // A window attached while visible starts its grace now, as before. One attached while
                // hidden starts it at the first pass that finds it visible (#356).
                if (NM.IsWindowVisible(_cabinet)) { _seenVisible = true; _firstVisibleTick = _attachTick; }
                ApplyLayout();

                if (App.Settings != null)
                {
                    App.Settings.Changed += OnSettingsChanged;
                    App.Settings.WidthChangedLive += OnSettingsChanged;
                }
                Log.Info("Attached sidebar to Explorer window " + _cabinet.ToString("X") +
                         " (content host " + _contentHost.ToString("X") + ")");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("TryAttach failed for " + _cabinet.ToString("X"), ex);
                SafeTeardownHost();
                return false;
            }
        }

        private void NavigateInThisWindow(string path)
        {
            App.Recents?.RecordNavigation(path);
            if (_navOverride != null) _navOverride(path);
            else ExplorerNavigator.NavigateAsync(_cabinet, path); // never block the input-attached UI thread
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            int w = ClampWidth(App.Settings.Current.SidebarWidthPx);
            if (w != _width)
            {
                _width = w;
                ApplyLayout();
            }
        }

        // The content hosts for one ApplyLayout pass, walked once and reused for measuring, checking,
        // and moving. Each of those used to walk the tabs again, so a pass walked them two or three
        // times, and the 1-second sweep runs a pass for every window
        // (prisant-labs/windows-explorer-powerpane#45). UI thread only; the enforcer walks live.
        private readonly List<IntPtr> _passHosts = new List<IntPtr>(4);

        private void CollectContentHosts(List<IntPtr> into)
        {
            into.Clear();
            for (var c = NextContentHost(IntPtr.Zero); c != IntPtr.Zero; c = NextContentHost(c)) into.Add(c);
        }

        private bool _inPass;

        /// <summary>Reposition the content host and the sidebar. Called on attach and on relayout.</summary>
        public void ApplyLayout()
        {
            // A pass that re-entered before the first finished would refill _passHosts while the first
            // is still reading it. The next event or sweep catches up instead.
            if (_inPass) return;
            _inPass = true;
            try { ApplyLayoutPass(); }
            finally { _inPass = false; }
        }

        /// <summary>How long a visible window with no toolbar measured may wait before it is taken as
        /// ready anyway.</summary>
        private const int ReadyGraceMs = 5000;

        /// <summary>The same for a window with tabs whose toolbar has not been laid out. On a busy PC that
        /// took 10 to 12 seconds, and a pane shown before it covers the place where the toolbar will be
        /// (#403).</summary>
        private const int ToolbarGraceMs = 30000;

        /// <summary>True when the first layout pass should hold: the window is not visible, or it is
        /// visible with no content top measured and the grace has not run out. The grace counts from
        /// the first pass that found the window visible, not from attach, because Windows 11 preloads
        /// Explorer windows hidden, sometimes for hours, and a grace counted from attach was already
        /// spent when such a window first showed, so it could accept a top of 0 (#356). The caller
        /// subtracts ticks with unchecked arithmetic, so a wrapped TickCount stays small and positive.</summary>
        internal static bool HoldForReadiness(bool visible, int top, int ticksSinceFirstVisible, bool toolbarPending)
        {
            if (!visible) return true;
            if (top > 0) return false;
            return ticksSinceFirstVisible < (toolbarPending ? ToolbarGraceMs : ReadyGraceMs);
        }

        internal enum ToolbarState { None, Pending, Hidden, LaidOut }

        /// <summary>What a toolbar window's place says. Explorer makes it as tall as the whole client area,
        /// and shrinks it to its real height as it lays the window out. In full screen its height is 0.</summary>
        internal static ToolbarState ToolbarStateOf(bool visible, int y, int height, int clientHeight)
        {
            if (!visible) return ToolbarState.Pending;
            if (height <= 0) return ToolbarState.Hidden;
            return y + height < clientHeight ? ToolbarState.LaidOut : ToolbarState.Pending;
        }

        /// <summary>Reads Explorer's own toolbar, which PowerPane never moves. bottom is where the content
        /// starts, and is 0 unless the toolbar is laid out.</summary>
        private ToolbarState ReadToolbar(NM.RECT client, out int bottom)
        {
            bottom = 0;
            var bar = NM.FindWindowEx(_cabinet, IntPtr.Zero, ToolbarClass, null);
            NM.RECT r;
            if (bar == IntPtr.Zero || !NM.GetWindowRect(bar, out r)) return ToolbarState.None;
            var tl = new NM.POINT { X = r.Left, Y = r.Top };
            NM.ScreenToClient(_cabinet, ref tl);
            var state = ToolbarStateOf(NM.IsWindowVisible(bar), tl.Y, r.Height, client.Height);
            if (state == ToolbarState.LaidOut) bottom = tl.Y + r.Height;
            return state;
        }

        /// <summary>True when a window with tabs has no toolbar yet, or one that is not laid out.</summary>
        private bool ToolbarPending(NM.RECT client)
        {
            if (!_tabbed) return false;
            int bottom;
            var state = ReadToolbar(client, out bottom);
            return state == ToolbarState.None || state == ToolbarState.Pending;
        }

        // ---- a window that does not answer (#399) ------------------------------------------------------
        // SetWindowPos on Explorer's tab waits for the thread that owns it. When that thread was hung with
        // its tab out of place, PowerPane's UI thread waited too, for 11 seconds in a test, and every other
        // pane with it. So the tab is asked for a sign of life first, with a time limit. IsHungAppWindow
        // cannot answer that: it still said no after 6.5 seconds. SWP_ASYNCWINDOWPOS would not wait, but a
        // move that lands late undoes a newer layout.

        /// <summary>How long a tab may take to answer before its window is left alone. Under the 500 ms
        /// that the freeze watch counts as a freeze.</summary>
        private const int AnswerLimitMs = 250;

        /// <summary>The same for a window that did not answer the last time, so that a long hang costs the
        /// UI thread little.</summary>
        private const int SilentAnswerLimitMs = 100;

        /// <summary>The least time between two questions to a window that did not answer. Location events
        /// come in runs, and each one would otherwise wait out its own limit. This is only the fallback:
        /// AskForAnswer hears at once when the window answers, but never from a tab that closed.</summary>
        private const int SilentAskEveryMs = 5000;

        // Set while the window does not answer. The enforcer thread reads it and keeps away too.
        private volatile bool _silent;
        private int _askedTick;   // when it was last asked in vain, UI thread only

        internal static int AnswerLimit(bool silent) { return silent ? SilentAnswerLimitMs : AnswerLimitMs; }

        /// <summary>Whether to ask a window now. Unchecked subtraction keeps it right across a TickCount
        /// wrap.</summary>
        internal static bool AskDue(bool silent, int nowTick, int askedTick)
        {
            return !silent || unchecked(nowTick - askedTick) >= SilentAskEveryMs;
        }

        /// <summary>True when every tab that has to move answers. Otherwise the whole pass must be skipped:
        /// a pane moved without its tabs would cover Explorer's content.</summary>
        private bool ContentAnswers(int x, int y, int cx, int cy)
        {
            if (!AskDue(_silent, Environment.TickCount, _askedTick)) return false;
            string step = UiStep.Enter("layout");
            try
            {
                foreach (var c in _passHosts)
                {
                    if (!NeedsMove(c, x, y, cx, cy)) continue;
                    IntPtr ignored;
                    // A tab that closed since the walk fails at once, and is no sign of a hang.
                    if (NM.SendMessageTimeout(c, NM.WM_NULL, IntPtr.Zero, IntPtr.Zero, NM.SMTO_ABORTIFHUNG,
                            (uint)AnswerLimit(_silent), out ignored) != IntPtr.Zero || !NM.IsWindow(c)) continue;
                    if (!_silent) Log.Info("layout held: a tab of window " + _cabinet.ToString("X") + " does not answer.");
                    _silent = true;
                    _askedTick = Environment.TickCount;
                    AskForAnswer(c);
                    return false;
                }
            }
            finally { UiStep.Leave(step); }
            SetAnswering();
            return true;
        }

        // Windows calls OnAnswer on the UI thread once the tab's thread has taken the message, however long
        // that is, and nothing waits meanwhile. A window that is busy and not hung, such as one still
        // opening on a loaded PC, is so laid out as soon as it can be. The callback can come after the pane
        // is gone, so it is static and finds the window by number.
        private static readonly NM.SendAsyncProc AnswerProc = OnAnswer;
        private static readonly Dictionary<long, ExplorerWindow> Asked = new Dictionary<long, ExplorerWindow>();
        private static long _lastQuestion;
        private long _question;   // this window's open question, 0 for none

        private void AskForAnswer(IntPtr tab)
        {
            Asked.Remove(_question);   // an answer to an older question no longer matters
            _question = ++_lastQuestion;
            Asked[_question] = this;
            if (!NM.SendMessageCallback(tab, NM.WM_NULL, IntPtr.Zero, IntPtr.Zero, AnswerProc, new IntPtr(_question)))
                Asked.Remove(_question);
        }

        private static void OnAnswer(IntPtr hwnd, uint msg, IntPtr question, IntPtr result)
        {
            ExplorerWindow win;
            if (!Asked.TryGetValue(question.ToInt64(), out win)) return;
            Asked.Remove(question.ToInt64());
            try
            {
                win.SetAnswering();
                win.ApplyLayout();
            }
            catch (Exception ex) { Log.Error("layout after an answer", ex); } // it must not reach Windows
        }

        private void SetAnswering()
        {
            if (!_silent) return;
            _silent = false;
            Log.Info("layout goes on for window " + _cabinet.ToString("X") + ".");
        }

        private void ApplyLayoutPass()
        {
            if (_applying || _host == null) return;
            if (!NM.IsWindow(_cabinet)) return;
            // A tab that closes after this walk only makes its SetWindowPos fail harmlessly, and the
            // next pass walks again.
            CollectContentHosts(_passHosts);
            if (_passHosts.Count == 0) return;

            NM.RECT client;
            if (!NM.GetClientRect(_cabinet, out client)) return;
            int w = client.Width;
            int h = client.Height;
            int width = EffWidth();
            if (w <= width + 40 || h <= 0) return; // too small to split sanely
            // Counted here and not in ProbeStrip, which measures every 5 s and would miss a window
            // that was resized and put back in between (#375).
            CountWidthChange(client, ref _lastClientW, ref _stripWidthChanges);

            int top = MeasureContentTop(client, _passHosts);

            // Hold everything until the window is actually presented and its toolbar has laid out.
            // Attaching mid-load measured contentTop as 0, which placed the strip over the toolbar and
            // shifted the content away while the strip's own window was still hidden, leaving the blank
            // gap on the left. Require the cabinet visible and a real content top, with a time fallback
            // so a window that never reports a toolbar still attaches.
            if (!_ready)
            {
                if (!NM.IsWindowVisible(_cabinet)) return;
                if (!_seenVisible) { _seenVisible = true; _firstVisibleTick = Environment.TickCount; }
                if (HoldForReadiness(true, top, unchecked(Environment.TickCount - _firstVisibleTick),
                        top <= 0 && ToolbarPending(client))) return;
            }

            int contentH = h - top;
            // Before anything of ours is shown or moved, the first showing included. A drag moves only the
            // pane, which is our own window, so it needs no answer.
            bool yielding = Yielding;
            if (!yielding)
            {
                if (AllContentPlaced(_passHosts, width, top, w - width, contentH)) SetAnswering();
                else if (!ContentAnswers(width, top, w - width, contentH)) return;
                // Waiting for an answer lets other messages in, and one of them can have closed the window.
                if (_disposed || _host == null) return;
            }

            // Before _ready, which lets the enforcer in. It places the window by this field, and it used to
            // read the 0 measured at attach and move the tabs back over the toolbar (#403).
            _contentTop = top;
            if (!_ready)
            {
                _ready = true;
                // Place the strip before revealing it, so it never flashes at its creation spot.
                NM.SetWindowPos(_host.Handle, NM.HWND_TOP, 0, top, width, Math.Max(0, h - top), NM.SWP_NOACTIVATE);
                NM.ShowWindow(_host.Handle, NM.SW_SHOWNA);
                LogPaneShown();
                try { OnFirstShown?.Invoke(); } catch { } // brief hold-burst while Explorer settles the new window
            }

            // During a drag, leave Explorer's tabs where Explorer puts them and only keep the pane itself
            // the right size and on top. The pane is our own window, so moving it fights nothing. Once
            // the drag has changed the window's size, Explorer's tab sits at the left edge, so a pane
            // still showing would cover Explorer's tree: hide it for the rest of the drag, but only
            // while that tree is showing (see HidesForDrag).
            if (yielding)
            {
                // The size test runs first, so a title-bar move never walks Explorer's child windows.
                bool sizeChanged = w != _dragStartW || h != _dragStartH;
                if (!_paneHiddenForDrag && sizeChanged && HidesForDrag(sizeChanged, TreeShown()))
                {
                    _paneHiddenForDrag = true;
                    NM.ShowWindow(_host.Handle, NM.SW_HIDE);
                }
                if (!RectMatches(_host.Handle, 0, top, width, contentH))
                    NM.SetWindowPos(_host.Handle, NM.HWND_TOP, 0, top, width, contentH, NM.SWP_NOACTIVATE | NM.SWP_DEFERERASE);
                return;
            }

            int sidebarX = 0, sidebarY = top, sidebarW = width, sidebarH = contentH;
            int contentX = width, contentY = top, contentW = w - width, contentH2 = contentH;

            // Skip if every host is already where we want it (within tolerance) so we do not fight
            // Explorer's own identical relayout and create a feedback loop. Our own moves raise location
            // events that land back here, find everything placed, and stop.
            if (AllContentPlaced(_passHosts, contentX, contentY, contentW, contentH2)) return;

            bool verbose = _logCount < 3;
            if (verbose)
            {
                _logCount++;
                Log.Info("ApplyLayout cabinet=" + _cabinet.ToString("X") + " client=" + w + "x" + h +
                         " contentTop=" + top + " sidebar=(" + sidebarX + "," + sidebarY + " " + sidebarW + "x" + sidebarH +
                         ") content=(" + contentX + "," + contentY + " " + contentW + "x" + contentH2 + ")");
            }

            _applying = true;
            string step = UiStep.Enter("layout");
            try
            {
                // Independent SetWindowPos calls, NOT a DeferWindowPos batch. DeferWindowPos cannot
                // combine windows from different threads, and Explorer's content hosts live in another
                // process, so a batch silently fails and nothing moves. Separate calls each succeed:
                // every host that has drifted shifts right, and our sidebar is forced to the TOP so
                // Explorer's content can never paint over it (SetParent leaves it at the bottom).
                foreach (var c in _passHosts)
                {
                    if (!NeedsMove(c, contentX, contentY, contentW, contentH2)) continue;
                    NM.SetWindowPos(c, IntPtr.Zero, contentX, contentY, contentW, contentH2,
                        NM.SWP_NOZORDER | NM.SWP_NOACTIVATE | NM.SWP_DEFERERASE);
                }
                NM.SetWindowPos(_host.Handle, NM.HWND_TOP, sidebarX, sidebarY, sidebarW, sidebarH,
                    NM.SWP_NOACTIVATE | NM.SWP_DEFERERASE);
            }
            catch (Exception ex)
            {
                Log.Error("ApplyLayout failed", ex);
            }
            finally
            {
                UiStep.Leave(step);
                _applying = false;
            }

            if (verbose)
            {
                NM.RECT hr, cr;
                NM.GetWindowRect(_host.Handle, out hr);
                NM.GetWindowRect(_passHosts[0], out cr);
                Log.Info("  post-layout hostHwnd=" + _host.Handle.ToString("X") +
                         " hostScreenRect=(" + hr.Left + "," + hr.Top + " " + hr.Width + "x" + hr.Height + ")" +
                         " hostVisible=" + NM.IsWindowVisible(_host.Handle) +
                         " hostParentIsCabinet=" + (NM.GetParent(_host.Handle) == _cabinet) +
                         " | contentScreenRect=(" + cr.Left + "," + cr.Top + " " + cr.Width + "x" + cr.Height + ")");
            }
        }


        // ---- the "pane shown" line (#378), log only -------------------------------------------------

        /// <summary>Called once, as the pane first shows. The line says how long the window had been on
        /// screen, and how long ago PowerPane began building the pane. A window built hidden can have
        /// waited hours.</summary>
        private void LogPaneShown()
        {
            PostPaneShown(a => _host.Dispatcher.BeginInvoke(DispatcherPriority.Background, a),
                () => _shownStamp, _cabinet, _buildStamp, Stopwatch.GetTimestamp(), Stopwatch.Frequency,
                Log.Info);
        }

        /// <summary>Writes the "pane shown" line a turn of the message loop after the pane showed. A window
        /// that was shown while this thread was building panes still has its show event queued, so a line
        /// written at once would read unknown. The queued events are delivered first, and the show time is
        /// read then. The pane's own times are taken before the wait, and nothing about the pane waits.</summary>
        internal static void PostPaneShown(Action<Action> post, Func<long> shownStamp, IntPtr cabinet,
            long buildStamp, long paneStamp, long stampsPerSecond, Action<string> write)
        {
            post(() => write(FormatPaneShown(cabinet, ElapsedMs(shownStamp(), paneStamp, stampsPerSecond),
                ElapsedMs(buildStamp, paneStamp, stampsPerSecond))));
        }

        /// <summary>Whole milliseconds between two Stopwatch stamps, or -1 when there is no start stamp.
        /// An end before its start reads as 0: a show time comes from the tick clock, which steps by about
        /// 16 ms, so it can land just after the pane's own stamp.</summary>
        internal static long ElapsedMs(long fromStamp, long toStamp, long stampsPerSecond)
        {
            return fromStamp == 0 ? -1 : Math.Max(0, (toStamp - fromStamp) * 1000 / stampsPerSecond);
        }

        /// <summary>The text of the "pane shown" line: a handle and numbers only, no title or folder name.
        /// A negative shownToPaneMs means no show event was seen, such as for a window that was already
        /// open when PowerPane started.</summary>
        internal static string FormatPaneShown(IntPtr cabinet, long shownToPaneMs, long attachToPaneMs)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return "pane shown cabinet=" + cabinet.ToString("X") +
                " shownToPane=" + (shownToPaneMs < 0 ? "unknown" : shownToPaneMs.ToString(c) + "ms") +
                " attachToPane=" + attachToPaneMs.ToString(c) + "ms";
        }

        // ---- blank-strip detection (#346), log only -------------------------------------------------
        // A blank strip was measured once: SHELLDLL_DefView sat one pane width to the right inside its own
        // container (CtrlNotifySink) while the tab and the container were placed correctly. Nothing else
        // compares those two. This only measures and logs; it never moves, resizes or messages a window.

        /// <summary>The least time between two measurements of one window. The sweep runs every second on
        /// the UI thread, which shares Explorer's input queue.</summary>
        private const int StripMeasureIntervalMs = 5000;

        internal enum StripEvent { None, Appeared, Gone }

        private IntPtr _stripView, _stripBox;   // cached DefView and its container, revalidated before use
        private bool _stripMeasured;
        private int _stripLastTick;
        private int _stripRun;                  // consecutive measurements that looked like a strip
        private bool _stripReported;            // "appeared" was logged and "gone" has not been
        private int _stripClientW, _stripClientH; // client size when "appeared" was logged
        private IntPtr _stripStepView;          // the DefView the run and reported state describe (#346)
        private int _lastClientW;               // client width at the last layout pass, 0 before the first
        private int _stripWidthChanges;         // width changes since "appeared" was logged (#375)
        private int _stripSurvivedRun;          // consecutive strip measurements since the first of them
        private bool _stripSurvivedLogged;

        /// <summary>The run and the reported state describe one DefView. When the view being measured is
        /// not the one they were built on (another tab came to the front, or a navigation made a new
        /// view), they are cleared, so a probe of a different view is never read as the old strip going
        /// away or as a second strip. True when "appeared" had been logged for the old view.</summary>
        internal static bool StripResetForView(IntPtr previous, IntPtr current, ref int run, ref bool reported)
        {
            if (previous == current) return false;
            bool wasReported = reported;
            run = 0;
            reported = false;
            return wasReported;
        }

        /// <summary>True when a window last measured at lastTick is due again. Unchecked subtraction
        /// keeps it right across a TickCount wrap.</summary>
        internal static bool StripMeasureDue(bool measuredBefore, int nowTick, int lastTick)
        {
            return !measuredBefore || unchecked(nowTick - lastTick) >= StripMeasureIntervalMs;
        }

        /// <summary>Whether an offset of the DefView's left edge from its container's left edge is a
        /// strip: at least half the effective pane width, and never for a pane width of zero or less.</summary>
        internal static bool IsStripOffset(int offset, int paneWidth)
        {
            return paneWidth > 0 && offset > 0 && offset * 2 >= paneWidth;
        }

        /// <summary>One measurement's verdict. A strip must show on two measurements in a row before
        /// "appeared" is reported, so a layout caught mid-change is not reported. After an appearance,
        /// the first measurement at or near zero reports "gone"; any other offset leaves it reported.
        /// run counts consecutive strip-like measurements; reported says "appeared" was logged.</summary>
        internal static StripEvent StripStep(int offset, int paneWidth, ref int run, ref bool reported)
        {
            if (reported)
            {
                if (Math.Abs(offset) <= 2)
                {
                    reported = false;
                    run = 0;
                    return StripEvent.Gone;
                }
                return StripEvent.None;
            }
            if (!IsStripOffset(offset, paneWidth)) { run = 0; return StripEvent.None; }
            run++;
            if (run < 2) return StripEvent.None;
            reported = true;
            return StripEvent.Appeared;
        }

        /// <summary>Whether the client width differs from the one before. The first measurement is no
        /// change. A height change does not count, because the strip is a horizontal offset.</summary>
        internal static bool WidthChanged(int lastWidth, int width)
        {
            return lastWidth > 0 && width != lastWidth;
        }

        /// <summary>Counts a layout pass that found a new width, and keeps the width for the next pass. It
        /// takes the whole rectangle, so a test can show that a new height alone counts nothing.</summary>
        internal static void CountWidthChange(NM.RECT client, ref int lastWidth, ref int changes)
        {
            int width = client.Width;
            if (WidthChanged(lastWidth, width)) changes++;
            lastWidth = width;
        }

        /// <summary>Whether a reported strip has outlived a width change. True once, on the second strip
        /// measurement in a row after one, because the first can come before Explorer has laid the window
        /// out again. Until this, a strip that a resize did not heal logged nothing (#375).</summary>
        internal static bool StripSurvived(int offset, int paneWidth, int widthChangesSinceAppear, ref int run, ref bool logged)
        {
            if (logged || widthChangesSinceAppear <= 0 || !IsStripOffset(offset, paneWidth)) { run = 0; return false; }
            run++;
            if (run < 2) return false;
            logged = true;
            return true;
        }

        /// <summary>Forgets the width changes and the survived state, for a strip that just appeared or
        /// ended, and for a view that was not the one measured last.</summary>
        internal static void StripSurvivedReset(ref int run, ref bool logged, ref int changes)
        {
            run = 0;
            logged = false;
            changes = 0;
        }

        /// <summary>Called from the watcher's sweep. Does nothing for a window that is not ready,
        /// hidden, minimized or being dragged, and measures each other window at most every 5 s.</summary>
        public void ProbeStrip()
        {
            if (_disposed || _host == null || !_ready || _applying || Yielding) return;
            int now = Environment.TickCount;
            if (!StripMeasureDue(_stripMeasured, now, _stripLastTick)) return;
            if (!NM.IsWindow(_cabinet) || !NM.IsWindowVisible(_cabinet) || NM.IsIconic(_cabinet)) return;
            _stripMeasured = true;
            _stripLastTick = now;

            IntPtr tab = FrontTab();
            if (tab == IntPtr.Zero) return;
            if (!StripCacheValid(tab) && !FindStripView(tab)) return;

            NM.RECT view, box, client;
            if (!NM.GetWindowRect(_stripView, out view) || !NM.GetWindowRect(_stripBox, out box) ||
                !NM.GetClientRect(_cabinet, out client)) return;
            if (box.Width <= 0) return;

            int pane = EffWidth();
            int offset = view.Left - box.Left;
            // Asked of the view itself: StripResetForView is true only when a strip had been reported.
            if (_stripStepView != _stripView)
                StripSurvivedReset(ref _stripSurvivedRun, ref _stripSurvivedLogged, ref _stripWidthChanges);
            bool viewLost = StripResetForView(_stripStepView, _stripView, ref _stripRun, ref _stripReported);
            _stripStepView = _stripView;
            var ev = viewLost ? StripEvent.None : StripStep(offset, pane, ref _stripRun, ref _stripReported);
            if (viewLost)
            {
                // Not a heal: the probe moved to a different view, so say that instead of "gone".
                Log.Event("strip", "gone cabinet=" + _cabinet.ToString("X") + " viewChanged=True" +
                    " offsetNow=" + offset + " pane=" + pane);
                return;
            }
            bool survived = ev == StripEvent.None && _stripReported &&
                StripSurvived(offset, pane, _stripWidthChanges, ref _stripSurvivedRun, ref _stripSurvivedLogged);
            if (ev == StripEvent.None && !survived) return;

            int sinceAttach = unchecked(now - _attachTick) / 1000;
            int sinceShown = unchecked(now - _firstVisibleTick) / 1000;
            string common = "cabinet=" + _cabinet.ToString("X") + " offset=" + offset + " pane=" + pane +
                " view=" + _stripView.ToString("X") + " container=" + box.Width + " client=" + client.Width + "x" + client.Height +
                " sinceAttach=" + sinceAttach + "s sinceShown=" + sinceShown + "s";
            if (survived)
            {
                Log.Event("strip", "survived " + common + " clientAtAppear=" + _stripClientW + "x" + _stripClientH +
                    " widthChanges=" + _stripWidthChanges);
                return;
            }
            if (ev == StripEvent.Appeared)
            {
                _stripClientW = client.Width;
                _stripClientH = client.Height;
                Log.Event("strip", "appeared " + common);
            }
            else
            {
                bool changed = client.Width != _stripClientW || client.Height != _stripClientH;
                Log.Event("strip", "gone " + common + " clientAtAppear=" + _stripClientW + "x" + _stripClientH +
                    " clientChanged=" + changed + " viewChanged=False widthChanges=" + _stripWidthChanges);
            }
            StripSurvivedReset(ref _stripSurvivedRun, ref _stripSurvivedLogged, ref _stripWidthChanges);
        }

        private bool StripCacheValid(IntPtr tab)
        {
            return _stripView != IntPtr.Zero && _stripBox != IntPtr.Zero &&
                   NM.IsWindow(_stripView) && NM.IsWindow(_stripBox) &&
                   NM.GetParent(_stripView) == _stripBox && NM.IsChild(tab, _stripView) &&
                   NM.IsWindowVisible(_stripView);
        }

        /// <summary>Finds the one visible SHELLDLL_DefView under the tab whose parent is a
        /// CtrlNotifySink. False, with the cache cleared, when there is none or more than one.</summary>
        private bool FindStripView(IntPtr tab)
        {
            _stripView = _stripBox = IntPtr.Zero;
            IntPtr found, box;
            if (!FindStripViewIn(tab, out found, out box)) return false;
            _stripView = found;
            _stripBox = box;
            return true;
        }

        /// <summary>The search behind <see cref="FindStripView"/>, with no cache to touch, so the "Mark a
        /// glitch" command can measure without disturbing the probe's state (#361).</summary>
        private static bool FindStripViewIn(IntPtr tab, out IntPtr found, out IntPtr box)
        {
            IntPtr foundView = IntPtr.Zero, foundBox = IntPtr.Zero;
            int count = 0;
            NM.EnumChildWindows(tab, (h, l) =>
            {
                if (NM.ClassOf(h) != "SHELLDLL_DefView" || !NM.IsWindowVisible(h)) return true;
                IntPtr parent = NM.GetParent(h);
                if (parent == IntPtr.Zero || NM.ClassOf(parent) != "CtrlNotifySink") return true;
                count++;
                foundView = h;
                foundBox = parent;
                return count < 2;
            }, IntPtr.Zero);
            found = count == 1 ? foundView : IntPtr.Zero;
            box = count == 1 ? foundBox : IntPtr.Zero;
            return count == 1;
        }

        /// <summary>One line of numbers for the "Mark a glitch" tray command (#361): the cabinet handle in
        /// hex, the client size, the pane width, and the file list's offset inside its container, or
        /// "unknown" when it cannot be measured right now. It reads window rectangles, classes and, to find
        /// the front tab, tab titles, which are never logged. It never moves or messages a window, and it
        /// leaves the strip probe's cache and counters alone. Null for a window that is gone, not attached,
        /// hidden or minimized, whose sizes would mean nothing.</summary>
        public string MarkLine()
        {
            if (_disposed || _host == null || !NM.IsWindow(_cabinet)) return null;
            if (!NM.IsWindowVisible(_cabinet) || NM.IsIconic(_cabinet)) return null;
            NM.RECT client;
            if (!NM.GetClientRect(_cabinet, out client)) return null;
            string offset = "unknown";
            IntPtr tab = FrontTab();
            IntPtr view, box;
            NM.RECT v, b;
            if (tab != IntPtr.Zero && FindStripViewIn(tab, out view, out box) &&
                NM.GetWindowRect(view, out v) && NM.GetWindowRect(box, out b))
                offset = (v.Left - b.Left).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return FormatMarkLine(_cabinet, client.Width, client.Height, EffWidth(), offset);
        }

        /// <summary>The text of <see cref="MarkLine"/>: numbers only, no title or folder name.</summary>
        internal static string FormatMarkLine(IntPtr cabinet, int clientWidth, int clientHeight, int paneWidth, string offset)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return "cabinet=" + cabinet.ToString("X") + " client=" + clientWidth.ToString(c) + "x" + clientHeight.ToString(c) +
                " pane=" + paneWidth.ToString(c) + " listOffset=" + offset;
        }

        public bool IsApplying { get { return _applying; } }

        /// <summary>True while the user drags this window. The tabs are then left where Explorer puts
        /// them until the drag ends; see ExplorerWatcher._sizing for why.</summary>
        public volatile bool Yielding;

        private bool _paneHiddenForDrag;      // UI thread only
        private int _dragStartW, _dragStartH; // client size when the drag began

        /// <summary>A drag of this window began. The pane stays up until the drag changes the window's
        /// size; ApplyLayout then decides whether to hide it (HidesForDrag).</summary>
        public void BeginDrag()
        {
            NM.RECT client;
            if (NM.GetClientRect(_cabinet, out client)) { _dragStartW = client.Width; _dragStartH = client.Height; }
            Yielding = true;
        }

        /// <summary>The drag ended, or it is being abandoned: reapply the split once, then show the pane
        /// if the drag hid it. Showing it after the layout pass means it reappears beside Explorer's tree
        /// rather than over it. It is shown even when that pass returns early, such as for a window too
        /// narrow to split, so a drag can never leave the pane hidden.</summary>
        public void EndDrag()
        {
            Yielding = false;
            ApplyLayout();
            if (!_paneHiddenForDrag) return;
            _paneHiddenForDrag = false;
            if (_host != null && _ready && !_disposed) NM.ShowWindow(_host.Handle, NM.SW_SHOWNA);
        }

        /// <summary>
        /// Whether the pane hides for the rest of a drag. During a drag Explorer's tab goes back to the
        /// window's left edge (#99), so a pane left up covers Explorer's own navigation tree. #102 hid the
        /// pane for every resize, which left an empty strip in a window with Explorer's navigation pane
        /// turned off, so 4.1.0 kept it up for every resize, which covered the tree in every window that
        /// shows one. The pane now hides only when both hold: the drag has changed the window's size,
        /// so a title-bar move or a click on the border never makes it blink, and the window shows
        /// Explorer's tree, so a window without one never shows an empty strip.
        /// </summary>
        internal static bool HidesForDrag(bool sizeChanged, bool treeShown)
        {
            return sizeChanged && treeShown;
        }

        /// <summary>The tab in front: the one the title names when the window has several tabs, else the
        /// first content host. Window handles only, so it is cheap enough for the drag path.</summary>
        private IntPtr FrontTab()
        {
            if (!_tabbed) return NextContentHost(IntPtr.Zero);
            bool fellBack;
            long h = ExplorerNavigator.FrontTabHandle(_cabinet, out fellBack);
            return h == 0 ? NextContentHost(IntPtr.Zero) : new IntPtr(h);
        }

        /// <summary>True when the top tab shows Explorer's navigation tree. It is read live from the
        /// window, not from the navigation-pane setting, because a window applies that setting only when
        /// it next opens a folder, and Explorer drops the tree on its own in a very narrow window. The
        /// tab in front is the one the window title names, not the first child, which Explorer does not
        /// always keep on top (#357, as #349 found for navigation).</summary>
        private bool TreeShown()
        {
            IntPtr tab = FrontTab();
            if (tab == IntPtr.Zero) return false;
            bool shown = false;
            NM.EnumChildWindows(tab, (h, l) =>
            {
                if (NM.ClassOf(h) != "SysTreeView32") return true;
                if (NM.ClassOf(NM.GetParent(h)) != "NamespaceTreeControl" || !NM.IsWindowVisible(h)) return true;
                NM.RECT r;
                if (NM.GetWindowRect(h, out r) && r.Width > 0 && r.Height > 0) { shown = true; return false; }
                return true;
            }, IntPtr.Zero);
            return shown;
        }

        /// <summary>
        /// Hold the content pane and sidebar in place using only Win32 calls, safe to invoke from the
        /// background enforcer thread. It reads nothing from WPF, acts only when something has drifted,
        /// and corrects Explorer's activation reset within a couple milliseconds so the move is never
        /// presented to the screen.
        /// </summary>
        public void EnforceFast()
        {
            var host = _hostHandle;
            if (_disposed || host == IntPtr.Zero) return;
            if (!_ready) return; // nothing is shifted or shown until the window is presented
            if (_applying || Yielding) return;
            if (_silent) return; // a move would hold this thread until the window recovers (#399)
            if (!NM.IsWindow(_cabinet)) return;

            NM.RECT client;
            if (!NM.GetClientRect(_cabinet, out client)) return;
            int w = client.Width, h = client.Height;
            int width = EffWidth(), top = _contentTop;
            if (w <= width + 40 || h <= 0) return;
            int contentH = h - top;

            for (var c = NextContentHost(IntPtr.Zero); c != IntPtr.Zero; c = NextContentHost(c))
            {
                if (!NeedsMove(c, width, top, w - width, contentH)) continue;
                NM.SetWindowPos(c, IntPtr.Zero, width, top, w - width, contentH,
                    NM.SWP_NOZORDER | NM.SWP_NOACTIVATE | NM.SWP_DEFERERASE);
            }
            if (!RectMatches(host, 0, top, width, contentH))
            {
                NM.SetWindowPos(host, NM.HWND_TOP, 0, top, width, contentH,
                    NM.SWP_NOACTIVATE | NM.SWP_DEFERERASE);
            }
        }

        // True if hwnd already sits at (x,y,cx,cy) in cabinet client coordinates, within a 2px slop.
        private bool RectMatches(IntPtr hwnd, int x, int y, int cx, int cy)
        {
            NM.RECT r;
            if (!NM.GetWindowRect(hwnd, out r)) return false;
            var tl = new NM.POINT { X = r.Left, Y = r.Top };
            NM.ScreenToClient(_cabinet, ref tl);
            return Near(tl.X, x) && Near(tl.Y, y) && Near(r.Width, cx) && Near(r.Height, cy);
        }

        // True when a content host sits somewhere other than (x,y,cx,cy). A tab Explorer has not sized
        // yet is left alone: its first layout raises a location event that brings it back here.
        private bool NeedsMove(IntPtr hwnd, int x, int y, int cx, int cy)
        {
            NM.RECT r;
            if (!NM.GetWindowRect(hwnd, out r) || r.Width <= 0 || r.Height <= 0) return false;
            var tl = new NM.POINT { X = r.Left, Y = r.Top };
            NM.ScreenToClient(_cabinet, ref tl);
            return !(Near(tl.X, x) && Near(tl.Y, y) && Near(r.Width, cx) && Near(r.Height, cy));
        }

        private bool AllContentPlaced(List<IntPtr> hosts, int x, int y, int cx, int cy)
        {
            foreach (var c in hosts)
            {
                if (NeedsMove(c, x, y, cx, cy)) return false;
            }
            return true;
        }

        private static bool Near(int a, int b) { return Math.Abs(a - b) <= 2; }

        // Content top in cabinet client coordinates (below the toolbar/ribbon band). Every tab shares it.
        // The highest reading wins, because a tab Explorer is still creating can sit at the client's top
        // edge for a moment, and reading 0 from it would pull the pane and every tab up over the toolbar.
        private int MeasureContentTop(NM.RECT client)
        {
            var hosts = new List<IntPtr>(4);
            CollectContentHosts(hosts);
            return MeasureContentTop(client, hosts);
        }

        private int MeasureContentTop(NM.RECT client, List<IntPtr> hosts)
        {
            int best = 0;
            try
            {
                foreach (var c in hosts)
                {
                    NM.RECT r;
                    if (!NM.GetWindowRect(c, out r) || r.Width <= 0 || r.Height <= 0) continue;
                    var tl = new NM.POINT { X = r.Left, Y = r.Top };
                    NM.ScreenToClient(_cabinet, ref tl);
                    if (tl.Y >= 0 && tl.Y < client.Height && tl.Y > best) best = tl.Y;
                }
            }
            catch { }
            // PowerPane moves the tabs itself, so a 0 read from them can be its own earlier mistake, which
            // would then confirm itself on every pass. The toolbar is Explorer's alone (#403).
            if (best == 0) ReadToolbar(client, out best);
            return best;
        }

        /// <summary>Find the child window that hosts the folder content, so we can shift it right.</summary>
        private static IntPtr FindContentHost(IntPtr cabinet)
        {
            // Win10 folder windows nest the content in ShellTabWindowClass.
            var tab = NM.FindWindowEx(cabinet, IntPtr.Zero, "ShellTabWindowClass", null);
            if (tab != IntPtr.Zero) return tab;

            // Fallback: the largest direct child that is not our own sidebar.
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            NM.EnumChildWindows(cabinet, (h, l) =>
            {
                if (NM.GetParent(h) != cabinet) return true; // direct children only
                var cls = NM.ClassOf(h);
                if (cls == "PowerPaneSidebar") return true;
                NM.RECT rr;
                if (NM.GetWindowRect(h, out rr))
                {
                    long area = (long)Math.Max(0, rr.Width) * Math.Max(0, rr.Height);
                    if (area > bestArea) { bestArea = area; best = h; }
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        private static int ClampWidth(int w)
        {
            if (w < 160) return 160;
            if (w > 400) return 400;
            return w;
        }

        // ---- teardown --------------------------------------------------------

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Asked.Remove(_question);

            if (App.Settings != null)
            {
                App.Settings.Changed -= OnSettingsChanged;
                App.Settings.WidthChangedLive -= OnSettingsChanged;
            }

            // Detach the pane's text boxes before anything else. The restore below sends to Explorer's
            // thread, which can stall while Explorer shuts down, and a host that dies during that
            // stall would otherwise leave WPF's move/size hook walking up from a dead handle (#159).
            StaleSourceGuard.ReleaseContent(_host, "release pane content");

            // Restore Explorer's content hosts to full width so the window looks normal afterwards.
            string step = UiStep.Enter("pane-restore");
            try
            {
                if (_ready && NM.IsWindow(_cabinet))
                {
                    NM.RECT client;
                    if (NM.GetClientRect(_cabinet, out client))
                    {
                        int top = _contentTop;
                        for (var c = NextContentHost(IntPtr.Zero); c != IntPtr.Zero; c = NextContentHost(c))
                        {
                            NM.SetWindowPos(c, IntPtr.Zero, 0, top, client.Width, client.Height - top,
                                NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("restore content host failed", ex);
            }
            finally { UiStep.Leave(step); }

            SafeTeardownHost();
        }

        private void SafeTeardownHost()
        {
            _hostHandle = IntPtr.Zero; // stop the enforcer touching this window first
            try { _sidebar?.Detach(); } catch (Exception ex) { Log.Error("sidebar detach", ex); }
            try { _host?.Dispose(); } catch (Exception ex) { Log.Error("host dispose", ex); }
            _host = null;
            _sidebar = null;
        }
    }
}
