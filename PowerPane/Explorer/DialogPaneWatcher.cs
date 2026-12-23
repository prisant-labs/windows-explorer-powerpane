using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using PowerPane.Interop;
using PowerPane.Services;
using PowerPane.UI;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Attaches a PowerPane to file Open/Save common dialogs, honouring the same Pane Mode as real
    /// Explorer windows. Inside mode reparents the pane into the dialog and shifts its content; Beside
    /// mode places a follower pane against the dialog's edge; Off attaches nothing. Detection works on
    /// both the classic and the newer dialogs (a #32770 carrying a File name ComboBoxEx32), and the
    /// dialog is driven through DialogNavigator rather than the Explorer Shell automation.
    /// </summary>
    internal sealed class DialogPaneWatcher : IDisposable
    {
        private readonly Dictionary<IntPtr, FollowerPane> _beside = new Dictionary<IntPtr, FollowerPane>();
        private readonly Dictionary<IntPtr, DialogInsidePane> _inside = new Dictionary<IntPtr, DialogInsidePane>();
        private WinEventHook _life, _loc, _fg, _moveSize;
        private DispatcherTimer _sweep;
        private string _mode = "inside";

        // Per-HWND detection results. Without this, every foreground change and every sweep pass
        // re-enumerated the child tree of every open dialog in every app (Photoshop's dialogs have
        // dozens of children), on the UI thread. "Not a dialog" verdicts are re-checked a few times
        // shortly after, because dialogs build their controls lazily, then trusted; a "dialog"
        // verdict is stable. Entries drop when the window is destroyed, which also covers HWND reuse.
        private sealed class Verdict { public bool IsDialog; public int Tick; public int Rechecks; }
        private readonly Dictionary<IntPtr, Verdict> _verdicts = new Dictionary<IntPtr, Verdict>();
        private readonly HashSet<IntPtr> _loggedUnmatched = new HashSet<IntPtr>();
        private int _dumpsLogged;

        private bool IsFileDialogCached(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            Verdict v;
            if (_verdicts.TryGetValue(hwnd, out v))
            {
                if (v.IsDialog) return true;
                // Lazily built dialogs: give a "no" up to 6 more chances over the first seconds.
                if (v.Rechecks >= 6 || Environment.TickCount - v.Tick < 400) return false;
                v.Rechecks++;
                v.Tick = Environment.TickCount;
                v.IsDialog = DialogNavigator.IsFileDialog(hwnd);
                return v.IsDialog;
            }
            uint pid;
            NM.GetWindowThreadProcessId(hwnd, out pid);
            if (NM.ClassOf(hwnd) != "#32770" || IsOwnProcess(pid, OwnPid))
            {
                // Cheap class miss: cache as final so plain windows are never enumerated at all.
                // PowerPane's own pickers are final misses too: they list the pins themselves
                // (PickerPlaces), and a pane on them never sees a move or resize, because the shared
                // hook skips this process and only the one-second sweep would ever reach it.
                _verdicts[hwnd] = new Verdict { IsDialog = false, Tick = Environment.TickCount, Rechecks = 6 };
                return false;
            }
            var isDialog = DialogNavigator.IsFileDialog(hwnd);
            _verdicts[hwnd] = new Verdict { IsDialog = isDialog, Tick = Environment.TickCount };
            return isDialog;
        }

        private static readonly uint OwnPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>Whether a dialog belongs to PowerPane itself. A pid of 0 means the window was
        /// already gone when asked, which is not ours.</summary>
        internal static bool IsOwnProcess(uint windowPid, uint ownPid)
        {
            return windowPid != 0 && windowPid == ownPid;
        }

        private void ForgetWindow(IntPtr hwnd)
        {
            _verdicts.Remove(hwnd);
            _loggedUnmatched.Remove(hwnd);
            _attachErrors.Remove(hwnd);
            _gaveUp.Remove(hwnd);
        }

        // Failed inside attaches per dialog, and the dialogs PowerPane stopped trying for. A dialog
        // that refused the pane's window was reshaped, restored and tried again on every sweep, about
        // once a second, for as long as it stayed open (#351). Both are keyed by HWND and cleared when
        // the dialog is destroyed or found gone, so they stay small and a recycled HWND starts clean.
        private readonly Dictionary<IntPtr, int> _attachErrors = new Dictionary<IntPtr, int>();
        private readonly HashSet<IntPtr> _gaveUp = new HashSet<IntPtr>();

        private const int ErrorAccessDenied = 5;

        /// <summary>Failed inside attaches of any kind after which a dialog is left without a pane.</summary>
        internal const int MaxAttachErrors = 3;

        /// <summary>Whether to stop trying to put the inside pane in a dialog after a failed attach.
        /// Windows refusing the pane's window ("Access is denied", usually a dialog of a program running
        /// at a higher integrity level) will refuse it again, so one is enough. Any other error gets a
        /// few more tries, because a dialog closing mid-attach also lands here, but never an endless
        /// loop. The dialog gets no pane rather than a beside one: a window Windows will not let PowerPane
        /// parent may not take its navigation messages either, and a pane that cannot navigate is worse
        /// than none.</summary>
        internal static bool StopsTrying(int win32Error, int errorsSoFar)
        {
            return win32Error == ErrorAccessDenied || errorsSoFar >= MaxAttachErrors;
        }

        private void NoteAttachError(IntPtr hwnd, string owner, string stage, int win32Error)
        {
            int n;
            _attachErrors.TryGetValue(hwnd, out n);
            _attachErrors[hwnd] = ++n;
            if (!StopsTrying(win32Error, n)) return;
            _attachErrors.Remove(hwnd);
            _gaveUp.Add(hwnd);
            Log.Event("dialog", "the " + owner + " dialog " + hwnd.ToString("X") + " failed the inside pane " + n +
                " time(s), last while " + stage + " (Win32 error " + win32Error + "), so it stays without a pane " +
                "until it closes" + (win32Error == ErrorAccessDenied
                    ? "; Windows refused the pane's window, which usually means the app runs as administrator."
                    : "."));
        }

        public void Start()
        {
            _mode = CurrentMode();

            // Through HIDE rather than SHOW: a dialog is hidden before it is destroyed, and that is the
            // last moment its size can still be put back. Releasing only on DESTROY left the widened
            // size in place, and the shell records a dialog's size when it closes, so every Save As
            // reopened wider than the last until its buttons ran past the edge of the screen.
            _life = new WinEventHook(NM.EVENT_OBJECT_CREATE, NM.EVENT_OBJECT_HIDE);
            _life.Event += OnLife; _life.Install();
            _loc = new WinEventHook(NM.EVENT_OBJECT_LOCATIONCHANGE, NM.EVENT_OBJECT_LOCATIONCHANGE);
            _loc.Event += OnLoc; _loc.Install();
            _fg = new WinEventHook(NM.EVENT_SYSTEM_FOREGROUND, NM.EVENT_SYSTEM_FOREGROUND);
            _fg.Event += OnFg; _fg.Install();
            // A border drag on an inside dialog: the pane steps aside until release (#103).
            _moveSize = new WinEventHook(NM.EVENT_SYSTEM_MOVESIZESTART, NM.EVENT_SYSTEM_MOVESIZEEND);
            _moveSize.Event += OnMoveSize; _moveSize.Install();

            // A dialog's controls are not all present at creation, so a light sweep catches the ones the
            // create/show events miss, reapplies inside-mode layout, and prunes closed dialogs. The
            // verdict cache keeps each pass cheap, so the interval mostly affects late attachment of a
            // dialog whose SHOW event was missed; the FOREGROUND hook already covers the common case.
            // Render priority, not the default Background: a Background timer only runs when nothing else
            // is queued, so on a busy dispatcher it stops firing and a dialog that never takes the
            // foreground is never attached to at all. Rescan is wrapped because an exception escaping a
            // Tick tears the timer down for good.
            _sweep = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(1000)
            };
            _sweep.Tick += (s, e) =>
            {
                try { Rescan(); }
                catch (Exception ex) { Log.Error("dialog sweep", ex); }
            };
            _sweep.Start();

            if (App.Settings != null)
            {
                App.Settings.Changed += OnSettings;
                App.Settings.WidthChangedLive += OnWidthLive;
            }

            Log.Info("DialogPaneWatcher started. mode=" + _mode);
            Rescan();
        }

        private static string CurrentMode()
        {
            string windowMode = App.Settings != null ? App.Settings.Current.Mode : null;
            string dialogMode = App.Settings != null ? App.Settings.Current.DialogMode : null;
            return ResolveMode(windowMode, dialogMode);
        }

        /// <summary>Pure decision behind CurrentMode, pulled out so the "File dialogs" setting
        /// ships with a test that needs no window, no Settings, and no dialog on screen. "beside" and
        /// "off" on the dialog setting override the window mode for dialogs only; anything else
        /// (including "same", unset, or an unrecognized value) falls back to the window mode, which is
        /// today's behavior for anyone who predates this setting.</summary>
        internal static string ResolveMode(string windowMode, string dialogMode)
        {
            string w = (windowMode ?? "").Trim().ToLowerInvariant();
            w = (w == "beside") ? "beside" : (w == "off") ? "off" : "inside";

            string d = (dialogMode ?? "").Trim().ToLowerInvariant();
            if (d == "beside") return "beside";
            if (d == "off") return "off";
            return w;
        }

        private void OnSettings(object sender, EventArgs e)
        {
            string m = CurrentMode();
            if (m == _mode)
            {
                // A saved width reaches the inside panes here, once, at the end of a grip drag or from
                // Settings. They read the width only when they attached, so a drag in one dialog used
                // to resize every Explorer window's pane but not the dialog's own (#239).
                ApplyWidth();
                return;
            }
            _mode = m;
            TeardownAll();          // the next sweep rebuilds every open dialog under the new mode
            Rescan();
        }

        private void ApplyWidth()
        {
            int w = WidthPx(IntPtr.Zero);
            foreach (var kv in new List<KeyValuePair<IntPtr, DialogInsidePane>>(_inside))
            {
                kv.Value.SetWidth(w);
                if (kv.Value.Failed) DemoteToBeside(kv.Key);
            }
            PositionAllBeside();
        }

        /// <summary>A beside pane is PowerPane's own window and moving it disturbs nothing, so it follows
        /// the grip live, as the Explorer follower panes do.</summary>
        private void OnWidthLive(object sender, EventArgs e)
        {
            PositionAllBeside();
        }

        private void PositionAllBeside()
        {
            foreach (var kv in new List<KeyValuePair<IntPtr, FollowerPane>>(_beside)) PositionBeside(kv.Key, kv.Value);
        }

        private bool IsOwnPane(IntPtr h)
        {
            foreach (var kv in _beside) if (kv.Value.Handle == h) return true;
            return false;
        }

        // Handles currently having a pane built for them. Building one pumps the message queue, so a
        // window event delivered during the build re-enters Attach for the same dialog; without this
        // the re-entrant call finds the dictionaries still empty and builds a second pane on top of
        // the first.
        private readonly HashSet<IntPtr> _claiming = new HashSet<IntPtr>();

        private bool Attached(IntPtr hwnd)
        {
            return _beside.ContainsKey(hwnd) || _inside.ContainsKey(hwnd) || _claiming.Contains(hwnd);
        }

        private void OnLife(uint evt, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW || idChild != 0) return;
            if (evt == NM.EVENT_OBJECT_DESTROY) { ForgetWindow(hwnd); Detach(hwnd); return; }
            if (evt == NM.EVENT_OBJECT_HIDE) { if (Attached(hwnd)) Detach(hwnd); return; }
            // Probe on SHOW only: at CREATE the children are not built yet, so every #32770 anywhere
            // cost a full (and useless) child enumeration just to say "not yet".
            if (evt != NM.EVENT_OBJECT_SHOW) return;
            if (!IsOwnPane(hwnd) && IsFileDialogCached(hwnd)) Attach(hwnd);
        }

        private void OnLoc(uint evt, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW) return;
            if (_inside.TryGetValue(hwnd, out var win)) { win.Relayout(); if (win.Failed) DemoteToBeside(hwnd); }
            else if (_beside.TryGetValue(hwnd, out var pane)) PositionBeside(hwnd, pane);
        }

        // Inside mode needs nothing for a title-bar move, because the controls move with the dialog,
        // so a press on the border starts the inside pane's resize handling at once. A drag on the size
        // grip or a keyboard resize starts it at its first size change instead
        // (DialogInsidePane.UserResizeMissed, #234), and the end event below ends either. A beside pane is a separate top-level window, so it hides for a move or
        // resize of its dialog -- a title-bar drag included -- rather than trail it a frame late
        // through LOCATIONCHANGE (#147). A drag of the right edge alone keeps it up (#235).
        private void OnMoveSize(uint evt, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW) return;

            if (_beside.TryGetValue(hwnd, out var pane))
            {
                if (evt == NM.EVENT_SYSTEM_MOVESIZESTART) { pane.BeginDrag(); return; }
                pane.EndDrag();
                PositionBeside(hwnd, pane);
                return;
            }

            if (!_inside.TryGetValue(hwnd, out var win)) return;
            if (evt == NM.EVENT_SYSTEM_MOVESIZESTART) { if (ResizeBorder.CursorOn(hwnd)) win.BeginUserResize(); return; }
            win.EndUserResize();
            if (win.Failed) DemoteToBeside(hwnd);
        }

        // Attach a file dialog immediately when it gains focus. Log an unmatched #32770 once (with its
        // child tree) so any unfamiliar picker is easy to diagnose, without flooding the log.
        private void OnFg(uint evt, IntPtr hwnd, int idObject, int idChild, uint thread)
        {
            if (idObject != NM.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
            if (IsOwnPane(hwnd)) return;
            try
            {
                if (IsFileDialogCached(hwnd)) { Attach(hwnd); return; }
                // Diagnose unfamiliar pickers once per window, not on every focus change: the same
                // Photoshop dialog used to dump its child tree into the log a dozen times a session.
                if (NM.ClassOf(hwnd) == "#32770" && _loggedUnmatched.Add(hwnd) && _dumpsLogged < 12)
                {
                    _dumpsLogged++;
                    Log.Info("FG #32770 not matched as file dialog; children: " + DumpChildren(hwnd));
                }
            }
            catch (Exception ex) { Log.Error("dialog fg", ex); }
        }

        // Apps whose dialogs fought the inside shift. Their later dialogs go straight to beside, so a
        // known-hostile app (Photoshop) never flashes the inside attempt again this session. Keyed by
        // process name rather than pid, because Windows reuses pids and a fresh, innocent process
        // inherits a number already in this set and loses inside mode for no reason of its own.
        private static readonly HashSet<string> _besideApps =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Separate dialogs per app that moved their controls back over the inside pane this session.
        private static readonly Dictionary<string, int> _fights =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Dialogs an app must fight the inside pane in before all its dialogs go beside. One
        /// was enough before, and a single unexplained fight in a Select Folder dialog then sent every
        /// later dialog from that app beside while other apps' dialogs kept the pane inside, which read
        /// as the pane changing its mind. A truly hostile app costs one more inside attempt.</summary>
        internal const int FightsBeforeBeside = 2;

        /// <summary>Count one more dialog from <paramref name="owner"/> that fought the inside pane, and
        /// say whether the app now joins the beside list.</summary>
        internal static bool RecordFight(Dictionary<string, int> fights, string owner, int threshold)
        {
            if (fights == null || string.IsNullOrEmpty(owner) || owner == "unknown") return false;
            int n;
            fights.TryGetValue(owner, out n);
            fights[owner] = ++n;
            return n >= threshold;
        }

        private void Attach(IntPtr hwnd)
        {
            if (_mode == "off" || Attached(hwnd) || _gaveUp.Contains(hwnd)) return;

            // A dialog can take the foreground before it is shown. Until then its controls sit at
            // placeholder places: the file area fills the whole client over the address bar, and the
            // bottom toolbar is 0x0 at the corner. It moves them to their real places and applies the
            // size it remembered just before it shows. An inside pane attached in that gap recorded the
            // placeholders as the controls' own places and kept forcing them back, which hid the
            // address bar and the Hide Folders button of a narrow Save As. The SHOW event and the
            // sweep attach it once it is visible.
            if (!NM.IsWindowVisible(hwnd)) return;

            // Claim the dialog before anything is built for it. Creating a pane pumps the message
            // queue (WPF window creation and ShowWindow both do), and the dictionaries below are only
            // written once the pane is finished, so a window event arriving mid-build used to re-enter
            // here and build a second pane for the same dialog. The second one captured the controls
            // the first had already shifted as their original positions and shifted them again, which
            // is the Save As dialog that draws correctly and then jumps sideways with its controls cut
            // off at both edges.
            _claiming.Add(hwnd);
            try
            {
                var owner = DialogNavigator.Owner(hwnd);
                bool forceBeside = _besideApps.Contains(owner) || IsKnownHostile(owner);

                // Classic comdlg32 dialogs are laid out by comdlg32 and break if reparented or shifted,
                // and apps that fought the shift before are remembered, so both use the beside follower.
                // Everything else honours the pane mode.
                // Navigation drives the foreign dialog with window messages; run it on the worker so
                // a busy host app (Photoshop mid-save) can never stall our input-attached UI thread.
                // The app and the folder are both known only here, which is what makes Recent Apps and
                // the per-app folders possible at all. Recording comes after the navigation is queued
                // and runs on the general lane: it reads the program's version information and rewrites
                // recentapps.txt, and on the UI thread that held up the click before it reached the
                // navigation lane (prisant-labs/windows-explorer-powerpane#71).
                var ownerExe = NM.ExePathOf(hwnd);
                Action<string> nav = p =>
                {
                    WorkQueue.PostNavigation("navigate-dialog", () => DialogNavigator.Navigate(hwnd, p));
                    WorkQueue.Post("record-dialog-app", () => App.RecentApps?.RecordDialog(ownerExe, p));
                };
                ActiveDialog.App = owner;

                var kind = DialogNavigator.Classify(hwnd);
                if (kind == DialogNavigator.DialogKind.NotReady && _mode != "beside" && !forceBeside)
                    return; // half-built tree; the sweep looks again in a moment

                if (_mode == "beside" || forceBeside || kind == DialogNavigator.DialogKind.Classic)
                {
                    // Which route a dialog took was the one thing never recorded, so a pane quietly
                    // going beside when inside was configured looked identical to no pane at all.
                    Log.Info("the " + owner + " dialog " + hwnd.ToString("X") + " gets a beside pane (" +
                        (_mode == "beside" ? "pane mode is beside" :
                         forceBeside ? "this app is on the beside list" : "classic comdlg32 dialog") + ").");
                    var pane = new FollowerPane(hwnd, nav, owner);
                    _beside[hwnd] = pane;
                    PublishCounts();
                    PositionBeside(hwnd, pane);
                }
                else
                {
                    var win = new DialogInsidePane(hwnd, nav, owner);
                    if (win.TryAttach()) { _inside[hwnd] = win; PublishCounts(); }
                    else if (win.Failed)
                    {
                        // Too wide to widen on this screen. The log said it went beside, but nothing
                        // handed it over, so the dialog had no pane and the sweep retried, and logged,
                        // every second. The follower moves the dialog aside instead of reshaping it.
                        win.Dispose();
                        var pane = new FollowerPane(hwnd, nav, owner);
                        _beside[hwnd] = pane;
                        PublishCounts();
                        PositionBeside(hwnd, pane);
                    }
                    else
                    {
                        // Controls not ready yet, which the sweep retries, or an error, which counts
                        // toward giving up on this dialog (#351). Read the error before Dispose.
                        string stage = win.AttachErrorStage;
                        int code = win.AttachErrorCode;
                        win.Dispose();
                        if (stage != null) NoteAttachError(hwnd, owner, stage, code);
                    }
                }
            }
            catch (Exception ex) { Log.Error("attach dialog pane", ex); }
            finally { _claiming.Remove(hwnd); }
        }

        /// <summary>Move keyboard focus into the pane attached to a dialog, if one is.
        ///
        /// A dialog belongs to another process, so its thread owns the input queue that decides where
        /// focus goes. Borrowing that queue for the length of the call is what lets SetFocus land on our
        /// own hosted window rather than being ignored.</summary>
        public bool FocusPaneFor(IntPtr dialog)
        {
            IntPtr paneHandle = IntPtr.Zero;
            SidebarControl sidebar = null;

            DialogInsidePane inside;
            if (_inside.TryGetValue(dialog, out inside)) { paneHandle = inside.PaneHandle; sidebar = inside.Sidebar; }
            else
            {
                FollowerPane beside;
                if (_beside.TryGetValue(dialog, out beside)) { paneHandle = beside.Handle; sidebar = beside.Sidebar; }
            }
            if (paneHandle == IntPtr.Zero) return false;

            uint pid;
            uint theirs = NM.GetWindowThreadProcessId(dialog, out pid);
            uint ours = NM.GetCurrentThreadId();
            bool attached = theirs != ours && NM.AttachThreadInput(ours, theirs, true);
            try
            {
                // On purpose, so a menu's pending hand-back must not take the keyboard away again (#321).
                if (sidebar != null) sidebar.MenuKeyboard.Forget();
                NM.SetFocus(paneHandle);
                if (sidebar != null) sidebar.FocusSearch();
            }
            finally { if (attached) NM.AttachThreadInput(ours, theirs, false); }
            return true;
        }

        private void Detach(IntPtr hwnd)
        {
            if (_beside.TryGetValue(hwnd, out var pane)) { _beside.Remove(hwnd); try { pane.Close(); } catch { } }
            if (_inside.TryGetValue(hwnd, out var win)) { _inside.Remove(hwnd); try { win.Dispose(); } catch { } }
            PublishCounts();
            // With no dialog attached the per-app section goes back to listing every app.
            if (_beside.Count == 0 && _inside.Count == 0) ActiveDialog.App = null;
        }

        private void PositionBeside(IntPtr hwnd, FollowerPane pane)
        {
            // During a drag of the dialog, FollowerPane.PositionBeside hides the pane instead of
            // following it, and never moves the dialog the user has hold of (#147).
            if (!NM.IsWindow(hwnd) || !NM.IsWindowVisible(hwnd) || NM.IsIconic(hwnd)) { pane.Hide(); return; }
            NM.RECT r;
            if (NM.DwmGetWindowAttribute(hwnd, NM.DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(NM.RECT))) != 0)
            {
                if (!NM.GetWindowRect(hwnd, out r)) return;
            }
            pane.PositionBeside(r, WidthPx(hwnd));
        }

        /// <summary>Pane width in device pixels, as the user set it. The setting is already measured on
        /// their own screen, so it is used as written; converting it by the monitor's scale inflated it
        /// and left the pane and the space made for it disagreeing about how wide it was.</summary>
        private static int WidthPx(IntPtr forWindow)
        {
            int w = App.Settings != null ? App.Settings.Current.SidebarWidthPx : 220;
            if (w < 160) w = 160; if (w > 400) w = 400;
            return w;
        }

        private void Rescan()
        {
            if (_mode != "off")
            {
                NM.EnumWindows((hwnd, l) =>
                {
                    if (NM.IsWindowVisible(hwnd) && !Attached(hwnd) && IsFileDialogCached(hwnd))
                        Attach(hwnd);
                    return true;
                }, IntPtr.Zero);
            }

            var dead = new List<IntPtr>();
            foreach (var kv in _beside) if (!NM.IsWindow(kv.Key)) dead.Add(kv.Key);
            foreach (var kv in _inside) if (!NM.IsWindow(kv.Key)) dead.Add(kv.Key);
            foreach (var h in dead) Detach(h);

            // Snapshots from here down. Positioning and relayout both drive foreign windows, and a
            // destroy event arriving mid-pass removes an entry, so iterating the live dictionaries
            // would throw partway through and abandon the remaining panes.
            var besideNow = new List<KeyValuePair<IntPtr, FollowerPane>>(_beside);
            var insideNow = new List<KeyValuePair<IntPtr, DialogInsidePane>>(_inside);

            // Drop cached verdicts for windows that no longer exist, so the map cannot grow without
            // bound and a recycled HWND value is never trusted with a stale answer.
            if (_verdicts.Count > 0 || _attachErrors.Count > 0 || _gaveUp.Count > 0)
            {
                List<IntPtr> gone = null;
                foreach (var kv in _verdicts)
                    if (!NM.IsWindow(kv.Key)) (gone ?? (gone = new List<IntPtr>())).Add(kv.Key);
                foreach (var kv in _attachErrors)
                    if (!NM.IsWindow(kv.Key)) (gone ?? (gone = new List<IntPtr>())).Add(kv.Key);
                foreach (var h in _gaveUp)
                    if (!NM.IsWindow(h)) (gone ?? (gone = new List<IntPtr>())).Add(h);
                if (gone != null) foreach (var h in gone) ForgetWindow(h);
            }

            // A drag whose MOVESIZEEND never reached us (the dialog was destroyed mid-drag, or some
            // other way the event is lost) cannot hide a beside pane forever; the sweep clears the
            // flag once the safety cap elapses with the left button no longer down (#147).
            foreach (var kv in besideNow) kv.Value.DragSafetyExpired();

            foreach (var kv in besideNow) PositionBeside(kv.Key, kv.Value);
            foreach (var kv in insideNow) kv.Value.Relayout();

            // Hand any dialog that fought the inside shift over to the non-invasive beside follower.
            List<IntPtr> failed = null;
            foreach (var kv in insideNow) if (kv.Value.Failed) (failed ?? (failed = new List<IntPtr>())).Add(kv.Key);
            if (failed != null) foreach (var h in failed) DemoteToBeside(h);
        }

        // Apps known to run their own dialog layout, which fights the inside shift. Their dialogs skip
        // the inside attempt entirely so there is never a flash, on top of the learned set above.
        private static bool IsKnownHostile(string processName)
        {
            return !string.IsNullOrEmpty(processName) &&
                   processName.IndexOf("photoshop", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void DemoteToBeside(IntPtr hwnd)
        {
            bool fights = false;
            string context = null, detail = null;
            if (_inside.TryGetValue(hwnd, out var win))
            {
                fights = win.AppFightsLayout;
                context = win.FightContext;
                detail = win.HandOffDetail;
                _inside.Remove(hwnd);
                PublishCounts();
                try { win.Dispose(); } catch { }
            }
            // Remember the app, so its later dialogs skip the inside attempt entirely, only when its
            // dialogs moved their controls back over the pane in FightsBeforeBeside separate dialogs.
            // Remembering it for a width change put Edge on the list for the session after one resize
            // of its Save dialog (#103).
            var owner = DialogNavigator.Owner(hwnd);
            bool listed = fights && RecordFight(_fights, owner, FightsBeforeBeside);
            if (listed) _besideApps.Add(owner);
            if (!NM.IsWindow(hwnd) || _beside.ContainsKey(hwnd)) return;
            // owner (computed above) must reach FollowerPane's hostApp parameter the same way the two
            // other FollowerPane(hwnd, nav, owner) call sites in this file do: without it, the pane's
            // HostApp stays empty, and SidebarControl.BuildSection("quickactions") -- which hides the
            // section only when HostApp is set -- cannot tell this dialog follower apart from a real
            // Explorer window, so Quick actions would appear here and silently do nothing.
            var pane = new FollowerPane(hwnd, p => WorkQueue.PostNavigation("navigate-dialog", () => DialogNavigator.Navigate(hwnd, p)), owner);
            _beside[hwnd] = pane;
            PublishCounts();
            PositionBeside(hwnd, pane);
            var said = fights
                ? "the " + owner + " dialog " + hwnd.ToString("X") + " ran its own layout over the inside " +
                  "pane (" + (context ?? "no recorded action") + "), so it was handed to the beside follower" +
                  (listed ? " and that app's later dialogs skip the inside attempt for the rest of this session."
                          : "; that app's next dialog still tries inside.")
                : "the " + owner + " dialog " + hwnd.ToString("X") + " changed width under the inside pane, " +
                  "so this dialog alone was handed to the beside follower.";
            // The counts and sizes of the hand-off, so the next one can be explained from the log (#376).
            Log.Event("glitch", detail == null ? said : said + " " + detail);
        }

        private static string DumpChildren(IntPtr root)
        {
            var sb = new StringBuilder();
            int count = 0;
            NM.EnumChildWindows(root, (h, l) =>
            {
                sb.Append(NM.ClassOf(h)).Append(" | ");
                return ++count < 80;
            }, IntPtr.Zero);
            return sb.ToString();
        }

        private void TeardownAll()
        {
            foreach (var kv in _beside) { try { kv.Value.Close(); } catch { } }
            foreach (var kv in _inside) { try { kv.Value.Dispose(); } catch { } }
            _beside.Clear();
            _inside.Clear();
            PublishCounts();
        }

        /// <summary>Publishes this watcher's pane counts for the resource line, after any change to
        /// either dictionary. A single volatile write each, on this thread (#361).</summary>
        private void PublishCounts()
        {
            PaneCounts.SetDialogBeside(_beside.Count);
            PaneCounts.SetDialogInside(_inside.Count);
        }

        public void Dispose()
        {
            try { _sweep?.Stop(); } catch { }
            if (App.Settings != null)
            {
                App.Settings.Changed -= OnSettings;
                App.Settings.WidthChangedLive -= OnWidthLive;
            }
            try { _life?.Dispose(); } catch { }
            try { _loc?.Dispose(); } catch { }
            try { _fg?.Dispose(); } catch { }
            try { _moveSize?.Dispose(); } catch { }
            TeardownAll();
        }
    }
}
