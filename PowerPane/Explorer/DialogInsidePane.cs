using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Interop;
using System.Windows.Media;
using PowerPane.Interop;
using PowerPane.Services;
using PowerPane.UI;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.Explorer
{
    /// <summary>
    /// Inside-mode pane for a file dialog. A dialog is a flat set of controls (address bar, nav pane,
    /// file view, File name box, buttons) rather than one content host, so shifting a single child the
    /// way Explorer does leaves the rest overlapping the pane. This widens the dialog by the pane width
    /// and shifts every direct child right by that amount, clearing a strip on the left for a reparented
    /// pane. Original positions are stored so the shift is reapplied idempotently and fully restored on
    /// teardown.
    /// </summary>
    internal sealed class DialogInsidePane : IDisposable
    {
        private readonly IntPtr _dlg;
        private readonly Action<string> _navigate;
        private readonly string _hostApp;
        private readonly Dictionary<IntPtr, NM.RECT> _orig = new Dictionary<IntPtr, NM.RECT>();
        private HwndSource _host;
        private SidebarControl _sidebar;
        private int _width;
        private int _origWinW, _origWinH;
        private int _origWinX, _origWinY;
        private bool _moved;       // the dialog was nudged to keep the pane on screen
        private bool _attached, _disposed;
        private bool _applying, _shiftedOnce;
        private readonly DialogFightWindow _fight = new DialogFightWindow();
        private int _lastW, _lastH;      // dialog outer size at the previous relayout pass
        private int _attachTick;         // settle window for controls that are built lazily
        private int _firstAttachTick;    // the attach itself: a later resize restarts _attachTick
        private int _lastFullPass;       // throttles full passes triggered by pure moves/sweeps

        /// <summary>Set when the dialog fought the inside shift (reset its own size), so the watcher can
        /// drop this dialog to the non-invasive beside follower instead.</summary>
        public bool Failed { get; private set; }

        /// <summary>Set with Failed only when the dialog moved its controls back over the pane at an
        /// unchanged size, which is the app running its own layout (Photoshop). Only then should the app's
        /// later dialogs skip the inside attempt. A width change alone, which a user resize, a snap, or the
        /// dialog itself can make, says nothing about the app (#103).</summary>
        public bool AppFightsLayout { get; private set; }

        /// <summary>What the app was doing when the fight was seen, read before Restore resets the
        /// breadcrumb, so the watcher's glitch line can say what came just before it.</summary>
        public string FightContext { get; private set; }

        /// <summary>Set with Failed: the route that gave the dialog up, with its counts, sizes and times,
        /// for the watcher's glitch line. Numbers and fixed words only, never a title or a path (#376).
        /// </summary>
        public string HandOffDetail { get; private set; }

        private int _ownResizeRefits;    // times the pane was refitted after the dialog resized itself
        private const int MaxOwnResizeRefits = 3;
        private const int MinContentPx = 600; // at 96 DPI; narrower and the pane is fitted by widening
        private int _keepWinW;           // outer width teardown leaves, once the pane was fitted inside it
        private bool _userSizing;        // the user is dragging the dialog's border; the pane is hidden
        private int _userSizingSince;
        private const int UserSizingCapMs = 30000; // a lost end event cannot hide the pane for good

        public bool Attached { get { return _attached; } }

        /// <summary>The step at which the last TryAttach failed with an error, or null when it did not.
        /// A null after a false return means "not yet" (controls not built, off screen), which the
        /// sweep retries; a step name means something went wrong, which the watcher counts so a dialog
        /// that always fails is not reshaped and retried every second (#351).</summary>
        public string AttachErrorStage { get; private set; }

        /// <summary>The Win32 error behind AttachErrorStage, or 0 when there was none to read.</summary>
        public int AttachErrorCode { get; private set; }

        /// <summary>The hosted pane window, for moving keyboard focus into it.</summary>
        public IntPtr PaneHandle { get { return _host != null ? _host.Handle : IntPtr.Zero; } }

        public SidebarControl Sidebar { get { return _sidebar; } }

        public DialogInsidePane(IntPtr dlg, Action<string> navigate, string hostApp)
        {
            _dlg = dlg;
            _navigate = navigate;
            _hostApp = hostApp;
            _width = ClampWidth(App.Settings != null ? App.Settings.Current.SidebarWidthPx : 220);
        }

        public bool TryAttach()
        {
            if (_disposed || _attached) return _attached;
            if (!NM.IsWindow(_dlg)) return false;

            NM.RECT win;
            if (!NM.GetWindowRect(_dlg, out win)) return false;
            _origWinW = win.Width; _origWinH = win.Height;
            _origWinX = win.Left; _origWinY = win.Top;

            // The pane occupies a strip at the dialog's left, so it is only reachable when the dialog
            // sits inside the monitor's work area. A dialog opened hard against the left edge left that
            // strip off screen, which reads as the pane simply never appearing.
            var wa = NM.WorkAreaFor(_dlg);
            if (wa.Width <= 0 || wa.Height <= 0) return false;
            // Room beside the dialog matters only when it is to be widened. A dialog that shares its
            // width with the pane needs none, and one grown close to the screen's width used to be sent
            // beside here for want of it.
            int room = WantsSharedWidth(_origWinW, _width, MinContentPx * NM.DpiForWindow(_dlg) / 96)
                ? int.MaxValue : wa.Width - _origWinW;
            if (_width > room) _width = room;
            if (_width > wa.Width / 3) _width = wa.Width / 3;
            if (_width < 160)
            {
                // Widening would push the dialog's own buttons off the screen. The beside follower moves
                // the dialog aside instead of reshaping it, so hand it over.
                Failed = true;
                Log.Info("inside pane does not fit beside the " + PowerPane.Interop.DialogNavigator.Owner(_dlg) +
                    " dialog " + _dlg.ToString("X") + " on a " + wa.Width + "px work area, so it goes beside.");
                return false;
            }

            CaptureChildren();
            if (_orig.Count == 0) return false; // controls not built yet; caller retries

            // Reparenting a WPF host into another process's window is the least forgiving thing the app
            // does, so the breadcrumb names it and the app it is doing it to. A termination that never
            // reaches a managed handler still leaves this in the heartbeat.
            Log.Activity("attaching inside pane to the " + PowerPane.Interop.DialogNavigator.Owner(_dlg) +
                " dialog " + _dlg.ToString("X"));

            AttachErrorStage = null;
            AttachErrorCode = 0;
            string stage = "placing the dialog";
            string step = UiStep.Enter("dialog-attach");
            try
            {
                int newW;
                int minContent = MinContentPx * NM.DpiForWindow(_dlg) / 96;
                bool share = WantsSharedWidth(win.Width, _width, minContent);
                if (share && ShareWidth(win))
                {
                    // The pane took its strip from inside the dialog's own width, the way it does in an
                    // Explorer window, so the dialog keeps the size it opened at.
                    newW = win.Width;
                    // The pane sits at the dialog's left edge, so a dialog restored partly off the work
                    // area (after a monitor was removed, say) is brought on screen, as a widened one is,
                    // and Restore puts it back where it was.
                    int left = ClampStart(win.Left, newW, wa.Left, wa.Right);
                    int top = ClampStart(win.Top, win.Height, wa.Top, wa.Bottom);
                    if (left != win.Left || top != win.Top)
                    {
                        NM.SetWindowPos(_dlg, IntPtr.Zero, left, top, 0, 0,
                            NM.SWP_NOSIZE | NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                        _moved = true;
                    }
                }
                else
                {
                    // A dialog that would not shrink is widened after all, so the room beside it that
                    // was not checked for sharing has to be checked now, or it would grow off screen.
                    if (share)
                    {
                        _width = Math.Min(_width, Math.Min(wa.Width - _origWinW, wa.Width / 3));
                        if (_width < 160)
                        {
                            Failed = true;
                            Log.Info("the " + PowerPane.Interop.DialogNavigator.Owner(_dlg) + " dialog " +
                                _dlg.ToString("X") + " would not shrink to share its width and has no room to " +
                                "widen, so it goes beside.");
                            return false;
                        }
                    }
                    // Widen the dialog by the pane width (grow the right edge), then push every child right so
                    // the left strip is free. The full-width file view ends up filling the wider area exactly.
                    newW = _origWinW + _width;
                    int left = win.Left, top = win.Top;
                    if (left + newW > wa.Right) left = wa.Right - newW;
                    if (left < wa.Left) left = wa.Left;
                    if (top + _origWinH > wa.Bottom) top = wa.Bottom - _origWinH;
                    if (top < wa.Top) top = wa.Top;
                    _moved = left != win.Left || top != win.Top;

                    NM.SetWindowPos(_dlg, IntPtr.Zero, left, top, newW, _origWinH,
                        NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                }

                stage = "moving the dialog's controls";
                ShiftChildren(out _);
                Repaint();

                stage = "building the pane";
                NM.RECT client; NM.GetClientRect(_dlg, out client);
                var p = new HwndSourceParameters("PowerPaneSidebar")
                {
                    ParentWindow = _dlg,
                    WindowStyle = unchecked((int)(NM.WS_CHILD | NM.WS_VISIBLE | NM.WS_CLIPSIBLINGS | NM.WS_CLIPCHILDREN)),
                    ExtendedWindowStyle = unchecked((int)NM.WS_EX_NOACTIVATE),
                    PositionX = 0, PositionY = 0, Width = _width, Height = client.Height
                };
                _sidebar = new SidebarControl();
                _sidebar.HostApp = _hostApp;   // set before Attach, which is what builds the sections
                _sidebar.HostWindow = _dlg;
                _sidebar.Attach(_navigate);
                stage = "creating the pane's window in the dialog";
                _host = new HwndSource(p);
                // HwndSource swallows a failed CreateWindowEx and disposes itself, so the object can come
                // back already dead. Assigning RootVisual to that throws, which is every caught exception
                // this method has ever logged.
                if (_host.IsDisposed || _host.Handle == IntPtr.Zero)
                {
                    Log.Info("dialog inside pane host window was not created for " + _dlg.ToString("X") + "; retrying later.");
                    AttachErrorStage = stage;
                    Restore();
                    return false;
                }
                stage = "showing the pane";
                _host.RootVisual = _sidebar;
                bool dark = App.Theme != null && App.Theme.IsDark;
                _host.CompositionTarget.BackgroundColor = dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3);
                NM.ShowWindow(_host.Handle, NM.SW_SHOWNA);

                _attached = true;
                _shiftedOnce = true;
                _attachTick = Environment.TickCount;
                _firstAttachTick = _attachTick;
                // From zero, the throttle in Relayout would read as "just ran" while the tick count
                // is negative (#376).
                _lastFullPass = _attachTick;
                _lastW = newW;
                _lastH = _origWinH;
                Log.Info("dialog inside pane attached to " + _dlg.ToString("X") +
                    (_keepWinW > 0 ? " within its own width" : ", widened by the pane"));
                Log.Activity("idle");
                return true;
            }
            catch (Exception ex)
            {
                // The dialog can close (or its HwndSource die) between widening and hosting; put the
                // children and the dialog size back so a failed attach never leaves a shifted wreck.
                // The step and the Win32 error go to the watcher, which decides whether to try again:
                // a 4.7.0 log held 23 of these a second apart for one dialog, with neither the app,
                // the step nor the error named (#351).
                AttachErrorStage = stage;
                AttachErrorCode = Win32ErrorOf(ex);
                Log.Error("DialogInsidePane attach to the " + PowerPane.Interop.DialogNavigator.Owner(_dlg) +
                    " dialog " + _dlg.ToString("X") + " failed while " + stage +
                    " (Win32 error " + AttachErrorCode + ")", ex);
                Restore();
                return false;
            }
            finally { UiStep.Leave(step); }
        }

        /// <summary>The Win32 error code carried by an exception or any exception inside it, or 0.
        /// HwndSource reports a refused CreateWindowEx as a Win32Exception, sometimes wrapped.</summary>
        internal static int Win32ErrorOf(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                var w = e as System.ComponentModel.Win32Exception;
                if (w != null) return w.NativeErrorCode;
            }
            return 0;
        }

        /// <summary>True for the pane's own host window. HwndSourceParameters takes a window NAME, not a
        /// class name, so the host's class is WPF's generated HwndWrapper[...] and comparing the class
        /// against "PowerPaneSidebar" never matched. The pane was therefore captured as one of the
        /// dialog's controls and shifted right along with them every time the layout was reapplied.</summary>
        private bool IsOurPane(IntPtr h)
        {
            if (_host != null && h == _host.Handle) return true;
            return NM.TextOf(h) == "PowerPaneSidebar";
        }

        /// <summary>Ask the dialog to repaint itself and all its children.
        ///
        /// Moving another process's controls with SetWindowPos does not invalidate the area they came
        /// from, so whatever was drawn there stays on screen until something else paints over it. After
        /// a resize that leaves pieces of the pane stranded across the dialog's file list, which is the
        /// ghost text that appears over the rows.</summary>
        private void Repaint()
        {
            if (!NM.IsWindow(_dlg)) return;
            NM.RedrawWindow(_dlg, IntPtr.Zero, IntPtr.Zero,
                NM.RDW_INVALIDATE | NM.RDW_ERASE | NM.RDW_ALLCHILDREN | NM.RDW_UPDATENOW);
        }

        /// <summary>True when a dialog this wide can give up the pane's width and keep at least
        /// <paramref name="minContent"/> pixels for its own controls. Widening a dialog that could share
        /// is what made it reopen wider each time: the shell records the dialog's size as it closes,
        /// before the restore takes the pane's width back off, so a Select Folder dialog grew by exactly
        /// one pane width per open (1640, 1860, 2080, ... px in Windows Sandbox).</summary>
        internal static bool WantsSharedWidth(int dialogWidth, int paneWidth, int minContent)
        {
            return paneWidth > 0 && dialogWidth - paneWidth >= minContent;
        }

        /// <summary>Where a window of <paramref name="length"/> pixels starts so that it lies inside the
        /// area from <paramref name="areaStart"/> to <paramref name="areaEnd"/>, preferring its own start.
        /// A window longer than the area starts at the area's start. Works on negative coordinates, which
        /// a monitor left of or above the primary one has.</summary>
        internal static int ClampStart(int start, int length, int areaStart, int areaEnd)
        {
            if (start + length > areaEnd) start = areaEnd - length;
            if (start < areaStart) start = areaStart;
            return start;
        }

        /// <summary>At attach, make room for the pane inside the dialog's width, as FitInside does after
        /// the dialog resizes itself: shrink the dialog by the pane width so it lays its controls out for
        /// the space beside the pane, record those places, and return it to its own width. False, with
        /// the dialog at its own width and its controls recorded there, when it will not shrink.</summary>
        private bool ShareWidth(NM.RECT win)
        {
            int fullW = win.Width, h = win.Height, inner = fullW - _width;
            const uint keepPlace = NM.SWP_NOMOVE | NM.SWP_NOZORDER | NM.SWP_NOACTIVATE;
            _applying = true;
            try
            {
                NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, inner, h, keepPlace);
                NM.RECT sr;
                bool shrank = NM.GetWindowRect(_dlg, out sr) && Math.Abs(sr.Width - inner) <= 4;
                if (shrank) CaptureChildren();
                NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, fullW, h, keepPlace);
                if (!shrank || _orig.Count == 0)
                {
                    CaptureChildren();
                    return false;
                }
            }
            finally { _applying = false; }

            _origWinW = inner; _origWinH = h; _origWinX = win.Left; _origWinY = win.Top;
            _keepWinW = fullW; _moved = false;
            return true;
        }

        private void CaptureChildren()
        {
            _orig.Clear();
            _fight.ForgetPlaced();
            NM.EnumChildWindows(_dlg, (h, l) =>
            {
                if (NM.GetParent(h) != _dlg) return true;       // direct children only
                if (IsOurPane(h)) return true;
                NM.RECT r;
                if (NM.GetWindowRect(h, out r))
                {
                    var tl = new NM.POINT { X = r.Left, Y = r.Top };
                    NM.ScreenToClient(_dlg, ref tl);
                    _orig[h] = new NM.RECT { Left = tl.X, Top = tl.Y, Right = tl.X + r.Width, Bottom = tl.Y + r.Height };
                }
                return true;
            }, IntPtr.Zero);
        }

        // Capture controls that appeared after attach (some dialogs build controls lazily, so they were
        // not in the first pass and would otherwise sit unshifted, peeking out from under the pane).
        private void CaptureNewChildren()
        {
            NM.EnumChildWindows(_dlg, (h, l) =>
            {
                if (NM.GetParent(h) != _dlg) return true;
                if (_orig.ContainsKey(h) || IsOurPane(h)) return true;
                NM.RECT r;
                if (NM.GetWindowRect(h, out r))
                {
                    var tl = new NM.POINT { X = r.Left, Y = r.Top };
                    NM.ScreenToClient(_dlg, ref tl);
                    _orig[h] = new NM.RECT { Left = tl.X, Top = tl.Y, Right = tl.X + r.Width, Bottom = tl.Y + r.Height };
                }
                return true;
            }, IntPtr.Zero);
        }

        // Only move a control that is not already at its shifted position. Re-setting a window to the
        // place it already occupies still emits a location-change event, and that event is what fed the
        // oscillation; skipping no-op moves stops the feedback once the layout has settled.
        /// <summary>Move every recorded control to its shifted place, and say how many had to move,
        /// counting controls brought back inside their parent. Zero means the pass changed nothing.
        /// <paramref name="putBack"/> counts the controls that had reached their place and were found
        /// elsewhere, which is the dialog undoing the shift.</summary>
        private int ShiftChildren(out int putBack)
        {
            int moved = 0;
            putBack = 0;
            foreach (var kv in _orig)
            {
                if (!NM.IsWindow(kv.Key)) continue;
                var r = kv.Value;
                bool atPlace = AtTarget(kv.Key, r);
                if (_fight.Observe(kv.Key, atPlace)) putBack++;
                if (atPlace) continue; // already placed
                NM.SetWindowPos(kv.Key, IntPtr.Zero, r.Left + _width, r.Top, r.Width, r.Height,
                    NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                moved++;
                // The move is done when SetWindowPos returns, so a control that took its place is
                // known to have reached it even if the dialog moves it again before the next pass.
                _fight.Observe(kv.Key, AtTarget(kv.Key, r));
            }
            return moved + FitOverhangs();
        }

        /// <summary>True when a control sits at its shifted place with its recorded size.</summary>
        private bool AtTarget(IntPtr control, NM.RECT original)
        {
            NM.RECT cur;
            if (!NM.GetWindowRect(control, out cur)) return false;
            var tl = new NM.POINT { X = cur.Left, Y = cur.Top };
            NM.ScreenToClient(_dlg, ref tl);
            return Math.Abs(tl.X - (original.Left + _width)) <= 2 && Math.Abs(tl.Y - original.Top) <= 2 &&
                   Math.Abs(cur.Width - original.Width) <= 2 && Math.Abs(cur.Height - original.Height) <= 2;
        }

        /// <summary>Bring back inside its parent any control one level below a shifted control that now
        /// sticks out past that control's right edge.
        ///
        /// Widening the dialog makes it lay out its top bar for the wider size, and the shift then gives
        /// the bar's container back its own width. The band container inside it keeps the wider size,
        /// so its last band, the search box, sat past the container's edge and was clipped away (#238).
        /// The dialog never sizes that band container again on its own, so resizing it here is what makes
        /// it lay its bands out for the width they now have. Only visible controls that begin inside
        /// their parent are touched, and one that already fits is left alone, so a pass that changes
        /// nothing moves nothing.</summary>
        private int FitOverhangs()
        {
            int fitted = 0;
            foreach (var parent in _orig.Keys)
            {
                if (!NM.IsWindow(parent) || !NM.IsWindowVisible(parent)) continue;
                NM.RECT pr;
                if (!NM.GetWindowRect(parent, out pr)) continue;
                for (var c = NM.GetWindow(parent, NM.GW_CHILD); c != IntPtr.Zero; c = NM.GetWindow(c, NM.GW_HWNDNEXT))
                {
                    if (!NM.IsWindowVisible(c)) continue;
                    NM.RECT cr;
                    if (!NM.GetWindowRect(c, out cr)) continue;
                    int width = FittedWidth(cr.Left, cr.Right, pr.Left, pr.Right);
                    if (width == cr.Width) continue;
                    NM.SetWindowPos(c, IntPtr.Zero, 0, 0, width, cr.Height,
                        NM.SWP_NOMOVE | NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                    fitted++;
                }
            }
            return fitted;
        }

        /// <summary>The width a child spanning childLeft to childRight should have to end at its parent's
        /// right edge, in screen pixels. A child that already fits keeps its width, and one that starts
        /// outside the parent is not the overhang this fixes, so it keeps its width too.</summary>
        internal static int FittedWidth(int childLeft, int childRight, int parentLeft, int parentRight)
        {
            int width = childRight - childLeft;
            if (childRight <= parentRight) return width;
            if (childLeft < parentLeft || childLeft >= parentRight) return width;
            return parentRight - childLeft;
        }

        /// <summary>Reapply the shift and keep the pane full height. The dialog is widened once at attach
        /// and never re-widened here, because re-widening fought dialogs (such as Photoshop's Save) that
        /// reset their own size, which oscillated many times a second.</summary>
        public void Relayout()
        {
            // Failed: the watcher is about to drop this pane. Restore moves foreign windows, which can
            // let a location event back in here before the host is gone, and that pass would judge the
            // half-restored dialog and describe the hand-off a second time.
            if (!_attached || _disposed || Failed || _applying || _host == null || !NM.IsWindow(_dlg)) return;
            if (_userSizing)
            {
                // The dialog lays itself out while its border is dragged; EndUserResize fits the pane
                // back in on release. The sweep ends a drag whose end event never arrived, once the
                // dialog's thread has left its move/size loop, or at the cap.
                int elapsed = unchecked(Environment.TickCount - _userSizingSince);
                if (elapsed > UserSizingCapMs ||
                    ExplorerWatcher.DragEndLost(_userSizingSince, Environment.TickCount, FollowerPane.MoveSizeLoopActive(_dlg)))
                    EndUserResize();
                return;
            }

            NM.RECT wr;
            if (!NM.GetWindowRect(_dlg, out wr)) return;

            bool sizeChanged = wr.Width != _lastW || wr.Height != _lastH;
            _lastW = wr.Width; _lastH = wr.Height;

            // A resize the border test at MOVESIZESTART did not recognise: a drag on the size grip,
            // which sits further in than the border band, or a keyboard resize. Treated as the dialog
            // resizing itself, it moved the controls at every step and then sent the dialog beside
            // (#234). Its first size change inside the move/size loop starts the same handling a
            // border drag gets. The loop test keeps the common Save dialog's own resize just after
            // attach, which runs outside any loop, on the fit-inside path below.
            if (UserResizeMissed(sizeChanged, sizeChanged && FollowerPane.MoveSizeLoopActive(_dlg)))
            {
                BeginUserResize();
                return;
            }

            int now = Environment.TickCount;
            bool settling = now - _attachTick < 2000; // lazily-built controls appear shortly after attach

            // Dragging the dialog fires a location event per pixel, but its controls are positioned
            // in client coordinates and move with it, so a pure move needs no work at all. Running a
            // full pass anyway used to trip the back-off after ~1.5 s of dragging, permanently
            // disabling maintenance for that dialog, which is what glitched Save dialogs afterwards.
            // Pure moves and sweep ticks get at most one full pass per 1.2 s as a safety net.
            if (!sizeChanged && !settling && now - _lastFullPass < 1200) return;
            _lastFullPass = now;

            // Detect the dialog re-laying out the controls we shifted. Photoshop's Save rebuilds itself on
            // navigation and moves its controls back over our pane (it does not change the window width).
            // If most controls are no longer where we put them, the dialog runs its own layout and inside
            // mode cannot hold, so restore it and let the watcher hand it to the beside follower.
            if (_shiftedOnce)
            {
                int off = 0, total = 0;
                foreach (var kv in _orig)
                {
                    if (!NM.IsWindow(kv.Key)) continue;
                    NM.RECT cr;
                    if (!NM.GetWindowRect(kv.Key, out cr)) continue;
                    var pt = new NM.POINT { X = cr.Left, Y = cr.Top };
                    NM.ScreenToClient(_dlg, ref pt);
                    total++;
                    if (Math.Abs(pt.X - (kv.Value.Left + _width)) > 3) off++; // not at the shifted target
                }
                // Any width other than the one set at attach means the dialog is no longer the size the
                // captured positions were recorded against, whether the dialog reset it or the user
                // dragged the corner. Those positions then describe nothing, and forcing the controls
                // back to them is what drew the buttons twice and left the bottom row misplaced until
                // the dialog was resized again. Only a narrower dialog used to be caught here.
                bool widthOff = Math.Abs(wr.Width - (_origWinW + _width)) > 4;
                bool controlsBack = total > 0 && off > total / 2;

                // A dialog that sets its own size after it appears (the common Save dialog opens at a
                // default size and applies the one it remembers a moment later, by which time the pane
                // is attached) has laid its controls out for that new size. Fit the pane to it, as at
                // attach, rather than giving up: giving up here was why the pane went beside on dialogs
                // nobody had touched (#103). A dialog that keeps doing it is handed over below.
                if (widthOff && _ownResizeRefits < MaxOwnResizeRefits)
                {
                    _ownResizeRefits++;
                    if (RefitAfterOwnResize(wr)) return;
                }

                if (controlsBack || widthOff)
                {
                    // Give up on the first pass and hand the dialog to the beside follower, which never
                    // touches its controls. Retrying holds the dialog in a broken state for as long as
                    // the fight lasts; the follower costs a pane position and nothing else. A dialog
                    // that changed width moves its controls as a matter of course, so only controls
                    // moved back at the same width count against the app.
                    Failed = true;
                    AppFightsLayout = controlsBack && !widthOff;
                    FightContext = Log.ActivitySnapshot();
                    var seen = _fight.Current(now); // this pass has not reached the count
                    seen.Most = off;
                    seen.SetSize(wr.Width, wr.Height);
                    HandOffDetail = DescribeHandOff("position", seen, total);
                    Restore();
                    return;
                }
            }

            int moved, putBack;
            _applying = true;
            string step = UiStep.Enter("dialog-layout");
            try { CaptureNewChildren(); moved = ShiftChildren(out putBack); }
            finally { UiStep.Leave(step); _applying = false; }

            // Moving another process's windows can let the dialog's destroy event in, which disposes
            // this pane.
            if (_disposed || _host == null) return;

            // A dialog that keeps putting its controls back owns its own layout, and no number of further
            // passes will change that. Pausing maintenance here left the pane sitting inside the dialog
            // while the dialog's content returned to where it wanted it, so the pane covered the file
            // list's first column and the controls beneath it. Hand it over instead, which is the same
            // outcome the position test above reaches for dialogs that move their controls back in one
            // go rather than by oscillating.
            if (_fight.Note(now, putBack, sizeChanged, wr.Width, wr.Height))
            {
                Failed = true;
                AppFightsLayout = true;
                FightContext = Log.ActivitySnapshot();
                HandOffDetail = DescribeHandOff("count", _fight.Current(now), _orig.Count);
                Restore();
                return;
            }

            bool hostResized = false;
            NM.RECT client, host;
            if (NM.GetClientRect(_dlg, out client) &&
                (!NM.GetWindowRect(_host.Handle, out host) || host.Width != _width || host.Height != client.Height))
            {
                NM.SetWindowPos(_host.Handle, NM.HWND_TOP, 0, 0, _width, client.Height, NM.SWP_NOACTIVATE);
                hostResized = true;
            }

            // A pass that moved nothing leaves the dialog as it was drawn. Repainting it anyway made the
            // dialog and every control in it erase and redraw, synchronously, about once a second for
            // as long as it was open, which was most of PowerPane's idle cost with a dialog open.
            if (NeedsRepaint(moved, hostResized, sizeChanged)) Repaint();
        }

        /// <summary>True when a relayout pass changed something on screen: a control moved, the pane's
        /// host was resized, or the dialog itself changed size.</summary>
        internal static bool NeedsRepaint(int moved, bool hostResized, bool sizeChanged)
        {
            return moved > 0 || hostResized || sizeChanged;
        }

        /// <summary>The dialog changed its own size, which the common Save dialog does just after it
        /// appears, to apply the size it recorded when it last closed. The pane is fitted inside that
        /// width rather than widening the dialog again: the shell records the size before the restore on
        /// hide can take the pane's width back off, so widening here made every Save As reopen one pane
        /// wider than the last. Only a dialog too narrow to give up the pane's width is widened, and the
        /// size it then records leaves room for the pane the next time. False hands the dialog over.</summary>
        private bool RefitAfterOwnResize(NM.RECT wr)
        {
            int minContent = MinContentPx * NM.DpiForWindow(_dlg) / 96;
            if (wr.Width - _width >= minContent && FitInside(wr))
            {
                Log.Info("dialog " + _dlg.ToString("X") + " resized itself to " + wr.Width + "x" + wr.Height +
                    "; the inside pane was fitted within that width.");
                return true;
            }
            return WidenAround(wr);
        }

        /// <summary>Make room for the pane without changing the dialog's outer size. Shrinking the dialog
        /// by the pane width makes it lay its controls out for the space beside the pane; those positions
        /// become the originals, and the dialog is widened back and the controls shifted, as at attach.
        /// False, with the dialog left at its size, when the dialog will not shrink that far.</summary>
        private bool FitInside(NM.RECT wr)
        {
            int fullW = wr.Width, h = wr.Height, inner = fullW - _width;
            const uint keepPlace = NM.SWP_NOMOVE | NM.SWP_NOZORDER | NM.SWP_NOACTIVATE;

            _applying = true;
            try
            {
                NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, inner, h, keepPlace);
                NM.RECT sr;
                if (!NM.GetWindowRect(_dlg, out sr) || Math.Abs(sr.Width - inner) > 4)
                {
                    NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, fullW, h, keepPlace);
                    return false;
                }
                CaptureChildren();
                NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, fullW, h, keepPlace);
                if (_orig.Count == 0) return false;
                ShiftChildren(out _);
            }
            finally { _applying = false; }

            // The originals describe the dialog at the inner width; teardown returns it to the full width
            // it chose, so the size it records is the size it reopens at.
            _origWinW = inner; _origWinH = h; _origWinX = wr.Left; _origWinY = wr.Top;
            _keepWinW = fullW; _moved = false;
            _lastW = fullW; _lastH = h;
            NM.RECT client;
            if (NM.GetClientRect(_dlg, out client))
                NM.SetWindowPos(_host.Handle, NM.HWND_TOP, 0, 0, _width, client.Height, NM.SWP_NOACTIVATE);
            Repaint();
            return true;
        }

        /// <summary>Take the dialog's current size and layout as the content size, then widen it by the
        /// pane and shift the controls, as TryAttach does. False when the wider dialog would not fit the
        /// work area or its controls cannot be read.</summary>
        private bool WidenAround(NM.RECT wr)
        {
            var wa = NM.WorkAreaFor(_dlg);
            int newW = wr.Width + _width;
            if (wa.Width <= 0 || newW > wa.Width) return false;

            _origWinW = wr.Width; _origWinH = wr.Height; _origWinX = wr.Left; _origWinY = wr.Top;
            _keepWinW = 0;

            // A control the dialog laid out again for its new size takes that place as its original.
            // One it left alone, often a hidden one, still sits where the last shift put it and keeps
            // the original recorded before, or the next shift would move it twice.
            foreach (var h in new List<IntPtr>(_orig.Keys))
            {
                NM.RECT cr;
                if (!NM.IsWindow(h) || !NM.GetWindowRect(h, out cr)) { _orig.Remove(h); continue; }
                var pt = new NM.POINT { X = cr.Left, Y = cr.Top };
                NM.ScreenToClient(_dlg, ref pt);
                var o = _orig[h];
                bool stillShifted = Math.Abs(pt.X - (o.Left + _width)) <= 3 && Math.Abs(pt.Y - o.Top) <= 3 &&
                                    Math.Abs(cr.Width - o.Width) <= 2 && Math.Abs(cr.Height - o.Height) <= 2;
                if (!stillShifted)
                    _orig[h] = new NM.RECT { Left = pt.X, Top = pt.Y, Right = pt.X + cr.Width, Bottom = pt.Y + cr.Height };
            }
            CaptureNewChildren();
            if (_orig.Count == 0) return false;

            int left = wr.Left;
            if (left + newW > wa.Right) left = wa.Right - newW;
            if (left < wa.Left) left = wa.Left;
            _moved = left != wr.Left;

            _fight.ForgetPlaced(); // the originals above are recorded anew
            _applying = true;
            try
            {
                NM.SetWindowPos(_dlg, IntPtr.Zero, left, wr.Top, newW, wr.Height, NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                ShiftChildren(out _);
            }
            finally { _applying = false; }

            _lastW = newW; _lastH = wr.Height;
            NM.RECT client;
            if (NM.GetClientRect(_dlg, out client))
                NM.SetWindowPos(_host.Handle, NM.HWND_TOP, 0, 0, _width, client.Height, NM.SWP_NOACTIVATE);
            Repaint();
            Log.Info("dialog " + _dlg.ToString("X") + " resized itself to " + wr.Width + "x" + wr.Height +
                ", too narrow to share; it was widened for the inside pane.");
            return true;
        }

        /// <summary>Take a new pane width, set by the pane's grip or by Settings. The dialog keeps its
        /// outer size and its content gives up or takes back the difference, the way FitInside fits the
        /// pane after a resize. The watcher calls this when the width is saved, at the end of a grip
        /// drag, not on every pixel: moving another process's controls that often is what fought
        /// dialogs before (#103). A width that would leave the content narrower than MinContentPx is
        /// cut down to what fits, and a dialog that will not shrink keeps the old width (#239).</summary>
        public void SetWidth(int widthPx)
        {
            int w = ClampWidth(widthPx);
            if (!_attached || _disposed || _host == null || !NM.IsWindow(_dlg)) return;
            if (_userSizing) { _width = w; return; } // EndUserResize fits the pane at this width

            NM.RECT wr;
            if (!NM.GetWindowRect(_dlg, out wr)) return;
            int minContent = MinContentPx * NM.DpiForWindow(_dlg) / 96;
            w = FitWidth(w, wr.Width, minContent);
            if (w == _width) return;

            int old = _width;
            _width = w;
            if (FitInside(wr))
            {
                _attachTick = Environment.TickCount; // controls placed late settle as they do after attach
                Log.Info("dialog " + _dlg.ToString("X") + " inside pane width " + old + " -> " + w + ".");
                return;
            }

            // FitInside left the dialog at its size and the captured positions alone, so shifting by
            // the old width again puts every control back where it was.
            _width = old;
            _applying = true;
            try { ShiftChildren(out _); }
            finally { _applying = false; }
            Repaint();
            Log.Info("dialog " + _dlg.ToString("X") + " would not shrink for a " + w +
                "px inside pane, so it keeps " + old + "px.");
        }

        /// <summary>The pane width a dialog of a given outer width can give: the requested width, cut
        /// down so the content keeps at least minContent, and never below the pane's own minimum of
        /// 160. Returns the request unchanged when it already fits.</summary>
        internal static int FitWidth(int requested, int dialogWidth, int minContent)
        {
            int w = ClampWidth(requested);
            int room = dialogWidth - minContent;
            if (w > room) w = room;
            return w < 160 ? 160 : w;
        }

        /// <summary>The user started dragging the dialog's border. The dialog lays its controls out at
        /// every step, which used to read as the dialog fighting the shift and sent the dialog, and every
        /// later dialog of its app, beside (#103). The pane hides and the dialog is left to lay itself out
        /// until the drag ends, as for Explorer windows (#102).</summary>
        public void BeginUserResize()
        {
            if (!_attached || _disposed || _host == null || _userSizing) return;
            _userSizing = true;
            _userSizingSince = Environment.TickCount;
            NM.ShowWindow(_host.Handle, NM.SW_HIDE);
        }

        /// <summary>True when a size change is the user resizing the dialog although the border test at
        /// the start of the drag said otherwise: the size changed while the dialog's thread runs a move
        /// or size loop. Only Relayout's pass that sees the change calls this, before any control moves.
        /// </summary>
        internal static bool UserResizeMissed(bool sizeChanged, bool moveSizeLoopActive)
        {
            return sizeChanged && moveSizeLoopActive;
        }

        /// <summary>The border drag ended: fit the pane back in at the size the user chose, which is also
        /// the size the dialog records and reopens at. A dialog whose minimum width will not leave room
        /// for the pane goes beside, alone.</summary>
        public void EndUserResize()
        {
            if (!_userSizing) return;
            _userSizing = false;
            if (!_attached || _disposed || _host == null || !NM.IsWindow(_dlg)) return;

            NM.RECT wr;
            if (!NM.GetWindowRect(_dlg, out wr)) return;
            // The dialog laid itself out at this size during the drag, so nothing captured before it
            // describes where its controls belong any longer. If the pane cannot fit, teardown leaves the
            // dialog where the user put it rather than at the size from before the drag.
            int known = _orig.Count; // for the hand-off line, before the list is emptied
            _orig.Clear();
            _fight.ForgetPlaced();
            _origWinW = wr.Width; _origWinH = wr.Height; _origWinX = wr.Left; _origWinY = wr.Top;
            _keepWinW = 0; _moved = false;
            if (!FitInside(wr))
            {
                Failed = true; // too narrow to share with the pane; AppFightsLayout stays false
                var seen = new DialogFightTotals();
                seen.SetSize(wr.Width, wr.Height);
                HandOffDetail = DescribeHandOff("narrow", seen, known);
                return;
            }
            _attachTick = Environment.TickCount; // controls placed late settle as they do after attach
            NM.ShowWindow(_host.Handle, NM.SW_SHOWNA);
        }

        private string DescribeHandOff(string route, DialogFightTotals seen, int known)
        {
            return FormatHandOff(route, seen, known, _width, _ownResizeRefits,
                unchecked(Environment.TickCount - _firstAttachTick));
        }

        /// <summary>The numbers of one hand-off, as the watcher's glitch line ends. <c>most</c> is the
        /// controls out of place at once, over the controls known.</summary>
        internal static string FormatHandOff(string route, DialogFightTotals seen, int known, int paneWidth,
            int refits, int sinceAttachMs)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "route={0} passes={1} putBack={2} most={3}/{4} sized={5} size={6}x{7}..{8}x{9} " +
                "span={10}ms pane={11} refits={12} sinceAttach={13:0.0}s",
                route, seen.Passes, seen.PutBack, seen.Most, known, seen.Sized, seen.MinWidth, seen.MinHeight,
                seen.MaxWidth, seen.MaxHeight, seen.SpanMs, paneWidth, refits, sinceAttachMs / 1000.0);
        }

        // Put every control back, return the dialog to its original size, and remove the pane host. Used
        // both on teardown and when the dialog is handed off to the beside follower.
        private void Restore()
        {
            Log.Activity("restoring the " + PowerPane.Interop.DialogNavigator.Owner(_dlg) + " dialog " +
                _dlg.ToString("X") + " to its own layout");
            // Detach the pane's text boxes first: the restore below sends to the dialog's thread, and
            // a dialog that dies while that call waits must not leave WPF's move/size hook walking up
            // from a dead handle (#159).
            StaleSourceGuard.ReleaseContent(_host, "release dialog pane content");
            try
            {
                if (NM.IsWindow(_dlg))
                {
                    foreach (var kv in _orig)
                    {
                        if (!NM.IsWindow(kv.Key)) continue;
                        var r = kv.Value;
                        NM.SetWindowPos(kv.Key, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                            NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                    }
                    uint flags = NM.SWP_NOZORDER | NM.SWP_NOACTIVATE | (_moved ? 0 : NM.SWP_NOMOVE);
                    NM.SetWindowPos(_dlg, IntPtr.Zero, _origWinX, _origWinY, _origWinW, _origWinH, flags);
                    // A pane fitted inside the dialog's own width leaves it at that width, laid out
                    // afresh by the size change, so the size the shell records is the one it opened at.
                    if (_keepWinW > 0)
                        NM.SetWindowPos(_dlg, IntPtr.Zero, 0, 0, _keepWinW, _origWinH,
                            NM.SWP_NOMOVE | NM.SWP_NOZORDER | NM.SWP_NOACTIVATE);
                }
            }
            catch (Exception ex) { Log.Error("DialogInsidePane restore", ex); }
            try { Repaint(); } catch { }
            try { _sidebar?.Detach(); } catch (Exception ex) { Log.Error("sidebar detach", ex); }
            try { _host?.Dispose(); } catch (Exception ex) { Log.Error("dialog pane host dispose", ex); }
            _host = null; _sidebar = null;
            Log.Activity("idle");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Restore();
            _orig.Clear();
        }

        private static int ClampWidth(int w) { return w < 160 ? 160 : (w > 400 ? 400 : w); }
    }
}
