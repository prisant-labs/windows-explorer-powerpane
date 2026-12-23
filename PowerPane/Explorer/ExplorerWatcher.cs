using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using PowerPane.Interop;
using PowerPane.Services;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Watches the desktop for Explorer folder windows and embeds a sidebar in each. Uses two
    /// out-of-process WinEvent hooks: one for create/destroy/show, one for location changes. No code
    /// runs inside explorer.exe, so a fault in PowerPane can never bring Explorer down.
    /// </summary>
    internal sealed class ExplorerWatcher : IDisposable
    {
        /// <summary>Raised when Windows reports a device arrival/removal, so drive lists refresh.</summary>
        public static event Action DrivesChanged;

        private const uint WM_DEVICECHANGE = 0x0219;

        private readonly Dictionary<IntPtr, ExplorerWindow> _windows = new Dictionary<IntPtr, ExplorerWindow>();
        // The windows waiting for a pane. See AttachPass.
        private readonly Dictionary<IntPtr, Waiting> _pending = new Dictionary<IntPtr, Waiting>();
        private int _arrivals;          // numbers the windows as they join the queue
        private bool _inAttachPass;     // building a pane can deliver events, the retry timer's tick included
        private bool _disposed;         // set first in Dispose. UI thread only.
        // When each folder window that has no pane yet was shown, as Stopwatch stamps, for the "pane shown"
        // line (#378). An entry leaves when the pane is attached or the window is gone. One whose attach gave
        // up stays, because the sweep queues that window again and no new show event comes.
        private readonly Dictionary<IntPtr, long> _shown = new Dictionary<IntPtr, long>();
        // Numbers each attach pass. Static, so a watcher that a settings change replaces
        // does not start the numbers again within one log session.
        private static int _attachPass;
        // The window whose pane is being built, which is not in _windows yet. UI thread only.
        private ExplorerWindow _building;

        private WinEventHook _lifecycleHook;   // CREATE / DESTROY / SHOW
        private WinEventHook _locationHook;     // LOCATIONCHANGE
        private WinEventHook _foregroundHook;   // SYSTEM_FOREGROUND
        private WinEventHook _moveSizeHook;     // SYSTEM_MOVESIZESTART / MOVESIZEEND
        private DispatcherTimer _retryTimer;
        private DispatcherTimer _sweepTimer;
        private HwndSource _deviceSink;

        // A snapshot of attached windows for the background enforcer to iterate without touching the
        // UI-thread dictionary or any WPF object.
        private readonly object _snapLock = new object();
        private readonly List<ExplorerWindow> _attached = new List<ExplorerWindow>();
        private Thread _enforcer;
        private volatile bool _stopEnforcer;
        // EnforceFast runs only in short bursts, triggered when a window first shows or is activated,
        // because those are the moments Explorer resets its content to full width outside a drag. There
        // is no constant poll.
        private volatile int _burstUntilTick;
        private readonly System.Threading.AutoResetEvent _burstSignal = new System.Threading.AutoResetEvent(false);
        private void Burst(int ms = 250) { _burstUntilTick = Environment.TickCount + ms; _burstSignal.Set(); }

        /// <summary>True while a burst that ends at untilTick is still running. Compares by subtraction,
        /// so it stays right when Environment.TickCount wraps. The end tick must be a time near now: a
        /// field left at 0 reads as running for as long as TickCount is negative.</summary>
        internal static bool BurstActive(int nowTick, int untilTick)
        {
            return unchecked(nowTick - untilTick) < 0;
        }

        // The window whose border the user is dragging. Explorer puts its tab back at full width on every
        // resize, programmatic ones included; outside a drag the correction lands before anyone sees it.
        // During a drag the steps come too fast, so reapplying the split after each one made Explorer's
        // tree and the file list jump under the pane and back about a hundred times in a two-second drag.
        // Holding the split from the enforcer only shortened each jump and made the border trail the
        // cursor, because each correction waits for Explorer's thread to finish its own layout first. So
        // the dragged window is left to Explorer until the drag ends, and the split is reapplied once on
        // release (prisant-labs/windows-explorer-powerpane#99). Leaving Explorer's layout alone puts the
        // left side of its content behind the pane for the drag, so the pane hides once the drag resizes
        // a window that shows Explorer's tree (ExplorerWindow.HidesForDrag). A lost end event is caught
        // by the sweep once Explorer's thread has left its move/size loop (DragEndLost), and the cap is
        // the last resort, so it can neither leave a window unmanaged nor keep its pane hidden.
        private ExplorerWindow _sizing;
        private int _sizingSinceTick;
        internal const int DragYieldCapMs = 30000;

        /// <summary>True while a drag that started at sinceTick is still within the cap. Compares by
        /// subtraction, so it stays right when Environment.TickCount wraps after 24.9 days.</summary>
        internal static bool DragYieldActive(int sinceTick, int nowTick)
        {
            int elapsed = unchecked(nowTick - sinceTick);
            return elapsed >= 0 && elapsed < DragYieldCapMs;
        }

        // How long a drag must have run before the sweep trusts "no move/size loop" to mean its end
        // event was lost, so a sweep that lands in the instant between the start event and the loop
        // check can never cut a real drag short.
        internal const int DragEndLostGraceMs = 1000;

        /// <summary>True when the sweep should release a dragged window: the drag started at least
        /// DragEndLostGraceMs ago and Explorer's thread is no longer in a move or size loop, so its
        /// MOVESIZEEND was lost. Without this, a lost end event kept the pane hidden until the cap,
        /// now that a resize hides it. Compares by subtraction for the TickCount wrap.</summary>
        internal static bool DragEndLost(int sinceTick, int nowTick, bool moveSizeLoopActive)
        {
            int elapsed = unchecked(nowTick - sinceTick);
            return elapsed >= DragEndLostGraceMs && !moveSizeLoopActive;
        }

        public void Start()
        {
            // No burst yet, so the last one ends now. Left at 0, the enforcer polled every few
            // milliseconds from start to the first pane on a PC up for 25 to 50 days (#378).
            _burstUntilTick = Environment.TickCount;

            _lifecycleHook = new WinEventHook(NM.EVENT_OBJECT_CREATE, NM.EVENT_OBJECT_SHOW);
            _lifecycleHook.Event += OnLifecycleEvent;
            _lifecycleHook.Install();

            _locationHook = new WinEventHook(NM.EVENT_OBJECT_LOCATIONCHANGE, NM.EVENT_OBJECT_LOCATIONCHANGE);
            _locationHook.Event += OnLocationEvent;
            _locationHook.Install();

            // Reapply the split the moment a window is activated, because Explorer recomputes its
            // layout to full width on activation, which is the remaining source of the focus flash.
            _foregroundHook = new WinEventHook(NM.EVENT_SYSTEM_FOREGROUND, NM.EVENT_SYSTEM_FOREGROUND);
            _foregroundHook.Event += OnForegroundEvent;
            _foregroundHook.Install();

            // Leave a window to Explorer for the length of a border drag (see _sizing).
            _moveSizeHook = new WinEventHook(NM.EVENT_SYSTEM_MOVESIZESTART, NM.EVENT_SYSTEM_MOVESIZEEND);
            _moveSizeHook.Event += OnMoveSizeEvent;
            _moveSizeHook.Install();

            _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _retryTimer.Tick += OnRetryTick;

            // Safety net: events can be missed, so sweep open Explorer windows once a second.
            _sweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            _sweepTimer.Tick += (s, e) => Rescan();
            _sweepTimer.Start();

            CreateDeviceSink();
            Rescan();

            // Background enforcer: holds every attached window's content pane in place faster than the
            // screen refreshes, so Explorer's reset on activation is corrected before it is ever shown.
            _enforcer = new Thread(EnforceLoop) { IsBackground = true, Name = "PowerPaneEnforcer", Priority = ThreadPriority.AboveNormal };
            _enforcer.Start();

            Log.Info("ExplorerWatcher started. lifecycleHook=" + (_lifecycleHook != null) + " locationHook=" + (_locationHook != null));
        }

        private void EnforceLoop()
        {
            var buffer = new List<ExplorerWindow>(8);
            while (!_stopEnforcer)
            {
                // Spin fast only inside a burst (a window just shown or activated). Outside a burst, the
                // split is held event-driven from OnLocationEvent, so there is no perpetual cross-process
                // poll to fight Explorer. A window being dragged is skipped (ExplorerWindow.Yielding).
                if (BurstActive(Environment.TickCount, _burstUntilTick))
                {
                    buffer.Clear();
                    lock (_snapLock) buffer.AddRange(_attached);
                    for (int i = 0; i < buffer.Count; i++)
                    {
                        try { buffer[i].EnforceFast(); } catch { }
                    }
                    Thread.Sleep(4); // ~250 Hz, but only for the brief burst
                }
                else
                {
                    _burstSignal.WaitOne(1000); // block with zero CPU until the next burst, 1s safety wake
                }
            }
        }

        /// <summary>One numbers-only line per attached window for the "Mark a glitch" tray command
        /// (#361). Call it on the UI thread: it only reads window rectangles.</summary>
        public List<string> MarkLines()
        {
            var windows = new List<ExplorerWindow>();
            lock (_snapLock) windows.AddRange(_attached);
            var lines = new List<string>();
            foreach (var win in windows)
            {
                try { var line = win.MarkLine(); if (line != null) lines.Add(line); }
                catch (Exception ex) { Log.Error("mark line", ex); }
            }
            return lines;
        }

        private void TrackAttached(ExplorerWindow win, bool add)
        {
            lock (_snapLock)
            {
                if (add) { if (!_attached.Contains(win)) _attached.Add(win); }
                else _attached.Remove(win);
                PaneCounts.SetExplorerInside(_attached.Count); // #361
            }
        }

        // ---- window lifecycle ------------------------------------------------

        private void OnLifecycleEvent(uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (_disposed || idObject != NM.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;

            if (eventType == NM.EVENT_OBJECT_DESTROY)
            {
                if (_windows.TryGetValue(hwnd, out var win))
                {
                    _windows.Remove(hwnd);
                    TrackAttached(win, false);
                    ForgetSizing(win);
                    win.Dispose();
                    Log.Info("Explorer window closed " + hwnd.ToString("X"));
                }
                _pending.Remove(hwnd);
                _shown.Remove(hwnd);
                return;
            }

            // CREATE or SHOW
            // A new Windows 11 tab in a window we already hold. Explorer sizes a new tab to full width as
            // it creates and activates it, so lay it out now and hold the split briefly while it settles.
            ExplorerWindow owner;
            IntPtr parent = NM.GetParent(hwnd);
            if (parent != IntPtr.Zero && _windows.TryGetValue(parent, out owner) && owner.IsContentHost(hwnd))
            {
                owner.ApplyLayout();
                Burst();
                return;
            }

            if (!IsExplorerFolder(hwnd)) return;
            // Before the held-window return, because a window that Windows preloads hidden is already held
            // when it is shown. This only notes the time: the pane still appears when it did before (#378).
            if (eventType == NM.EVENT_OBJECT_SHOW) NoteShown(hwnd);
            if (_windows.ContainsKey(hwnd)) return;
            QueueAttach(hwnd);
        }

        private void NoteShown(IntPtr hwnd)
        {
            // When Windows raised the event, not now: this thread hears it late when it is busy, and it is
            // busiest while it builds a pane.
            long shown = EventStamp(Stopwatch.GetTimestamp(), Stopwatch.Frequency, Environment.TickCount,
                WinEventHub.Default.EventTime);
            ExplorerWindow held;
            if (_windows.TryGetValue(hwnd, out held)) { held.NoteShown(shown); return; }
            _shown[hwnd] = shown; // kept for the next try, should this attach fail
            // Building a pane can deliver this event, and the window being built is not in _windows yet, so
            // it is told here.
            if (_building != null && _building.Cabinet == hwnd) _building.NoteShown(shown);
        }

        /// <summary>The Stopwatch stamp of the moment Windows raised an event: the stamp at delivery, less
        /// how long the event waited. An event's time is on the Environment.TickCount clock, and both are
        /// subtracted as unsigned, so the result stays right when that clock is negative or wraps. A wait
        /// that comes out negative reads as none.</summary>
        internal static long EventStamp(long deliveredStamp, long stampsPerSecond, int deliveredTick, uint eventTick)
        {
            int waited = unchecked((int)((uint)deliveredTick - eventTick));
            return deliveredStamp - Math.Max(0, waited) * stampsPerSecond / 1000;
        }

        /// <summary>The line written after each attach (#378): the number of the pass that built the pane,
        /// and how many windows were queued when that pass began. A handle and numbers only.</summary>
        internal static string FormatAttachPass(int pass, IntPtr cabinet, int queued)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return "attach pass=" + pass.ToString(c) + " cabinet=" + cabinet.ToString("X") + " queued=" + queued.ToString(c);
        }

        private void OnLocationEvent(uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW) return;

            if (_windows.TryGetValue(hwnd, out var win))
            {
                // Explorer moved or resized one of our tracked windows. Reapply the split.
                win.ApplyLayout();
                return;
            }

            // Explorer resets a content host to full width when the window activates or resizes, which
            // is the source of the flash on focus, and a new Windows 11 tab starts at full width. Catch
            // that move on the host itself and correct it immediately, before the next sweep, so the
            // shift looks instant. Location events fire system-wide, so the cheap parent lookup comes
            // first and the class check runs only for children of a window we hold.
            if (_windows.Count == 0) return;
            ExplorerWindow owner;
            IntPtr parent = NM.GetParent(hwnd);
            if (parent != IntPtr.Zero && _windows.TryGetValue(parent, out owner) && owner.IsContentHost(hwnd))
                owner.ApplyLayout();
        }

        private void OnForegroundEvent(uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (_windows.TryGetValue(hwnd, out var win)) { win.ApplyLayout(); Burst(); }
        }

        private void OnMoveSizeEvent(uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW || !_windows.TryGetValue(hwnd, out var win)) return;

            if (eventType == NM.EVENT_SYSTEM_MOVESIZESTART)
            {
                // A window still marked from a drag whose end event was lost is released first, so it
                // cannot stay unmanaged until the cap.
                var previous = _sizing;
                if (previous != null && previous != win) ForgetSizing(previous);
                _sizingSinceTick = Environment.TickCount;
                _sizing = win;
                win.BeginDrag();
                return;
            }

            if (_sizing != win) return;
            ForgetSizing(win);
            Burst(); // Explorer can lay out once more as the drag ends
        }

        // Manage a window normally again: its drag ended, its end event was lost, or it closed. EndDrag
        // reapplies the split; on a closed window that is a no-op.
        private void ForgetSizing(ExplorerWindow win)
        {
            if (_sizing == win) _sizing = null;
            win.EndDrag();
        }

        private static bool IsExplorerFolder(IntPtr hwnd)
        {
            if (!NM.IsWindow(hwnd)) return false;
            var cls = NM.ClassOf(hwnd);
            return cls == "CabinetWClass" || cls == "ExploreWClass";
        }

        /// <summary>A queued window: when it joined the queue, and how many attaches have failed.</summary>
        private sealed class Waiting
        {
            public int Arrival;
            public int Tries;
        }

        private void QueueAttach(IntPtr hwnd)
        {
            if (_disposed) return; // it would start the retry timer again
            if (!_pending.ContainsKey(hwnd)) _pending[hwnd] = new Waiting { Arrival = ++_arrivals };
            if (!_retryTimer.IsEnabled) _retryTimer.Start();
        }

        private static void DumpChildren(IntPtr hwnd)
        {
            try
            {
                Log.Info("Attach gave up on " + hwnd.ToString("X") + " class=" + NM.ClassOf(hwnd) + ". Direct children:");
                NM.EnumChildWindows(hwnd, (h, l) =>
                {
                    if (NM.GetParent(h) != hwnd) return true;
                    NM.RECT r;
                    NM.GetWindowRect(h, out r);
                    Log.Info("   child " + h.ToString("X") + " class='" + NM.ClassOf(h) + "' " +
                             r.Width + "x" + r.Height);
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Error("DumpChildren failed", ex); }
        }

        private void OnRetryTick(object sender, EventArgs e) { AttachPass(); }

        /// <summary>Attach at most one pane, so a start with many windows open does not build them all in
        /// one run on the UI thread, which shares Explorer's input queue (#378). The retry timer runs a
        /// pass while any window is queued. Building takes long enough for other windows to open and
        /// close, so the foreground window and the order are read again on every pass.</summary>
        private void AttachPass()
        {
            if (_disposed || _inAttachPass) return;
            if (_pending.Count == 0) { _retryTimer.Stop(); return; }

            _inAttachPass = true;
            try
            {
                int pass = ++_attachPass;
                int queued = _pending.Count;
                var arrivals = new List<KeyValuePair<IntPtr, int>>(queued);
                foreach (var kv in _pending) arrivals.Add(new KeyValuePair<IntPtr, int>(kv.Key, kv.Value.Arrival));
                WalkQueue(OrderForAttach(arrivals, NM.GetForegroundWindow()), DropIfDone,
                    hwnd => TryAttachQueued(hwnd, pass, queued));
            }
            finally { _inAttachPass = false; }
            if (_pending.Count == 0) _retryTimer.Stop();
        }

        /// <summary>The order a pass tries the queued windows in: the foreground window first, because
        /// someone is looking at it, then the others as they arrived. The int of each pair is the order of
        /// arrival, kept because a Dictionary promises no order.</summary>
        internal static List<IntPtr> OrderForAttach(IEnumerable<KeyValuePair<IntPtr, int>> queuedWithSequence, IntPtr foreground)
        {
            var byArrival = new List<KeyValuePair<IntPtr, int>>(queuedWithSequence);
            byArrival.Sort((a, b) => a.Value.CompareTo(b.Value));
            var order = new List<IntPtr>(byArrival.Count);
            foreach (var kv in byArrival) order.Insert(kv.Key == foreground ? 0 : order.Count, kv.Key);
            return order;
        }

        /// <summary>One walk over the queue. drop is asked about every window, and returns true for one
        /// that has left the queue. The others are tried in turn until one attaches, so a window that is
        /// not ready yet does not hold back those behind it.</summary>
        internal static void WalkQueue(List<IntPtr> order, Predicate<IntPtr> drop, Predicate<IntPtr> tryAttach)
        {
            bool attached = false;
            foreach (var hwnd in order)
                if (!drop(hwnd) && !attached) attached = tryAttach(hwnd);
        }

        // Drop a window that is gone or already held. A hidden window stays: it still gets a pane.
        private bool DropIfDone(IntPtr hwnd)
        {
            // A build that failed earlier in this pass can have delivered this window's destroy event.
            if (!_pending.ContainsKey(hwnd)) return true;
            if (NM.IsWindow(hwnd) && !_windows.ContainsKey(hwnd)) return false;
            _pending.Remove(hwnd);
            _shown.Remove(hwnd);
            return true;
        }

        private bool TryAttachQueued(IntPtr hwnd, int pass, int queued)
        {
            // Read before the build, which can deliver this window's destroy event and remove the entry.
            Waiting waiting;
            if (!_pending.TryGetValue(hwnd, out waiting)) return false;

            var win = new ExplorerWindow(hwnd);
            win.OnFirstShown = () => Burst(); // hold the split briefly the moment the strip first appears
            long shownAt;
            if (_shown.TryGetValue(hwnd, out shownAt)) win.NoteShown(shownAt); // before TryAttach can show the pane
            bool attached;
            string step = UiStep.Enter("pane-attach");
            var outer = _building;
            _building = win;
            try { attached = win.TryAttach(); }
            finally { _building = outer; UiStep.Leave(step); }

            if (!attached)
            {
                if (++waiting.Tries > 12)
                {
                    // Give up, but record the child window classes so we can see what the real
                    // content host is on this Windows build if ShellTabWindowClass was not found.
                    // The show time stays, because the sweep queues the window again.
                    DumpChildren(hwnd);
                    _pending.Remove(hwnd);
                    win.Dispose();
                }
                return false;
            }

            // A message delivered during the build can have replaced this watcher, after a change in
            // Settings. Nothing would manage or remove a pane stored now.
            if (_disposed) { win.Dispose(); return true; }

            _windows[hwnd] = win;
            TrackAttached(win, true);
            Burst();
            _pending.Remove(hwnd);
            _shown.Remove(hwnd);
            Log.Info(FormatAttachPass(pass, hwnd, queued));
            return true;
        }

        /// <summary>Re-sweep open Explorer windows. Reapplies layout to tracked ones, attaches new
        /// ones, and prunes windows whose DESTROY event was missed, so a lost event can no longer
        /// leak an ExplorerWindow (HwndSource + settings-event subscriptions) for the session.</summary>
        private static bool _stripProbeErrorLogged;

        public void Rescan()
        {
            // Iterate a snapshot. ApplyLayout drives windows in explorer.exe, and a destroy event that
            // lands mid-pass removes an entry, so walking the live dictionary would throw partway
            // through and leave the remaining windows unlaid. A drag whose end event was lost is
            // released first, so that window is laid out again in this pass.
            var sizing = _sizing;
            if (sizing != null)
            {
                int now = Environment.TickCount;
                if (!DragYieldActive(_sizingSinceTick, now) ||
                    DragEndLost(_sizingSinceTick, now, FollowerPane.MoveSizeLoopActive(sizing.Cabinet)))
                    ForgetSizing(sizing);
            }

            List<IntPtr> dead = null;
            foreach (var kv in new List<KeyValuePair<IntPtr, ExplorerWindow>>(_windows))
            {
                if (NM.IsWindow(kv.Key))
                {
                    kv.Value.ApplyLayout();
                    // Log-only detection (#346) must never disturb the sweep, but a probe that throws every
                    // time would leave the log silent, which reads as "no strip ever". Say so once.
                    try { kv.Value.ProbeStrip(); }
                    catch (Exception ex)
                    {
                        if (!_stripProbeErrorLogged) { _stripProbeErrorLogged = true; Log.Error("strip probe", ex); }
                    }
                }
                else (dead ?? (dead = new List<IntPtr>())).Add(kv.Key);
            }
            if (dead != null)
            {
                foreach (var hwnd in dead)
                {
                    ExplorerWindow win;
                    if (!_windows.TryGetValue(hwnd, out win)) continue;
                    _windows.Remove(hwnd);
                    TrackAttached(win, false);
                    ForgetSizing(win);
                    try { win.Dispose(); } catch (Exception ex) { Log.Error("prune dispose", ex); }
                    Log.Info("Explorer window pruned (missed destroy) " + hwnd.ToString("X"));
                }
            }

            ForgetGone(_shown, NM.IsWindow); // a window that gave up has no other way out if its destroy is missed

            // Ask Windows for the Explorer windows by class. Enumerating every top-level window and reading
            // each one's class made hundreds of reads and allocations a second to find a handful
            // (prisant-labs/windows-explorer-powerpane#44).
            foreach (var cls in ExplorerClasses)
            {
                for (var hwnd = NM.FindWindowEx(IntPtr.Zero, IntPtr.Zero, cls, null); hwnd != IntPtr.Zero;
                     hwnd = NM.FindWindowEx(IntPtr.Zero, hwnd, cls, null))
                {
                    if (NM.IsWindowVisible(hwnd) && !_windows.ContainsKey(hwnd)) QueueAttach(hwnd);
                }
            }
        }

        private static readonly string[] ExplorerClasses = { "CabinetWClass", "ExploreWClass" };

        /// <summary>Drop the show times of windows that no longer exist.</summary>
        internal static void ForgetGone(Dictionary<IntPtr, long> shown, Predicate<IntPtr> exists)
        {
            if (shown.Count == 0) return;
            foreach (var hwnd in new List<IntPtr>(shown.Keys))
                if (!exists(hwnd)) shown.Remove(hwnd);
        }

        // ---- device-change sink ---------------------------------------------

        private void CreateDeviceSink()
        {
            try
            {
                // Top-level hidden window. It must not be message-only, because message-only windows
                // do not receive the WM_DEVICECHANGE broadcast.
                var p = new HwndSourceParameters("PowerPaneDeviceSink")
                {
                    Width = 1,
                    Height = 1,
                    WindowStyle = unchecked((int)NM.WS_POPUP),
                    ExtendedWindowStyle = unchecked((int)NM.WS_EX_TOOLWINDOW) // keep it out of Alt+Tab
                };
                _deviceSink = new HwndSource(p);
                _deviceSink.AddHook(DeviceHook);
            }
            catch (Exception ex)
            {
                Log.Error("device sink create failed", ex);
            }
        }

        private IntPtr DeviceHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if ((uint)msg == WM_DEVICECHANGE)
            {
                try { DrivesChanged?.Invoke(); } catch (Exception ex) { Log.Error("DrivesChanged handler", ex); }
            }
            return IntPtr.Zero;
        }

        // ---- teardown --------------------------------------------------------

        public void Dispose()
        {
            // First, so that an event or a tick already on its way does nothing, and a pane being built
            // now is not stored.
            _disposed = true;
            _stopEnforcer = true;
            try { _burstSignal.Set(); } catch { } // wake the enforcer out of its idle wait so it can exit
            try { if (_enforcer != null && !_enforcer.Join(200)) { } } catch { }
            try { _burstSignal.Dispose(); } catch { }
            lock (_snapLock) { _attached.Clear(); PaneCounts.SetExplorerInside(0); } // #361

            // The hooks go before the panes, so removing a pane cannot bring an event back here.
            try { _lifecycleHook?.Dispose(); } catch { }
            try { _locationHook?.Dispose(); } catch { }
            try { _foregroundHook?.Dispose(); } catch { }
            try { _moveSizeHook?.Dispose(); } catch { }

            try { _retryTimer?.Stop(); } catch { }
            try { _sweepTimer?.Stop(); } catch { }

            foreach (var win in _windows.Values)
            {
                try { win.Dispose(); } catch (Exception ex) { Log.Error("window dispose", ex); }
            }
            _windows.Clear();
            _pending.Clear();
            _shown.Clear();

            try { _deviceSink?.Dispose(); } catch { }
        }
    }
}
