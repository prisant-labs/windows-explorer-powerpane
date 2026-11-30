using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PowerPane.Services;
using NM = PowerPane.Interop.NativeMethods;

namespace PowerPane.UI
{
    /// <summary>What to do with the keyboard once an inside pane's last open menu has closed.</summary>
    internal enum MenuKeyboardReturn
    {
        /// <summary>Leave focus where it is.</summary>
        Leave,
        /// <summary>Give focus back to the host's window that had it before the menu opened.</summary>
        GiveBack,
        /// <summary>The pane still has focus, but the window that had it before is gone or was never
        /// known. Give focus to the host's top-level window, so Explorer or the dialog picks a control
        /// itself and the keyboard does not stay stuck in the pane.</summary>
        GiveToHost,
        /// <summary>Focus is in another top-level window, such as a Rename prompt. Give it back the next
        /// time the host hands the pane the keyboard on its own.</summary>
        GiveBackOnReturn
    }

    /// <summary>
    /// Lends an inside pane the keyboard while one of its menus is open, so Escape and the arrow keys
    /// reach the menu (#321).
    /// </summary>
    /// <remarks>
    /// An inside pane is a child window of Explorer or a file dialog, created without activation, and
    /// a click into it moves no keyboard focus. Its menu opened with WPF focus but no Win32 focus, so
    /// Escape went to whatever the host had focused: Explorer's file list ignored it and the menu stayed
    /// open, and a Save As dialog took it as Cancel and closed. Measured in Windows Sandbox on
    /// 2026-11-30 with GetGUIThreadInfo: the host's own control kept the focus the whole time a pin menu
    /// was open.
    ///
    /// The keyboard has to move before the menu opens. Moving it into the pane while a menu is open
    /// closed the menu in the same measurement, so the loan is taken on ContextMenuOpening, or just
    /// before a menu opened in code sets IsOpen. Opening can be cancelled, and a right-click where there
    /// is no menu raises it too, so every menu lent for is tracked, and the keyboard goes back once none
    /// of them is open, checked after each close and once after each loan.
    ///
    /// One slot per pane, not per menu: moving straight from one row's open menu to another's can close
    /// the first menu before or after the second one opens, and the keyboard must stay with the pane
    /// until the last one closes.
    ///
    /// A prompt opened from the menu takes the keyboard on purpose, and the host remembers the pane as
    /// its focused window while the prompt is up, so when the prompt closes the host hands the pane the
    /// keyboard again. That return arrives as WM_SETFOCUS on the pane, and the loan gives the keyboard
    /// back then instead. That hand-back is used once, and anything that gives the pane the keyboard on
    /// purpose, such as the search box or the jump-to-pane key, cancels it through <see cref="Forget"/>,
    /// even after the hand-back was posted.
    /// </remarks>
    internal sealed class MenuKeyboardBorrow
    {
        private readonly SidebarControl _pane;
        private readonly List<ContextMenu> _menus = new List<ContextMenu>();
        private IntPtr _saved;
        private IntPtr _onReturn;
        private bool _borrowed;
        private bool _settlePosted;

        internal MenuKeyboardBorrow(SidebarControl pane) { _pane = pane; }

        /// <summary>Whether to take the keyboard for a menu about to open. Only an inside pane needs it:
        /// the desktop dock and the beside pane are top-level windows of their own. A pane that already
        /// has the keyboard, such as a row focused from the keyboard opening its menu with the menu key,
        /// keeps it, and there is nothing to give back. A pane already holding a loan for another menu
        /// keeps that loan.</summary>
        internal static bool ShouldBorrow(bool insidePane, bool alreadyBorrowed, bool focusInPane)
        {
            if (!insidePane) return false;
            if (alreadyBorrowed) return true;
            return !focusInPane;
        }

        /// <summary>What to do once the last menu has closed. Never to a window that is gone: an inline
        /// rename or a navigation can destroy the control that had focus, and the host then decides.
        /// Only while the pane still has the keyboard: a click into another of the host's controls took
        /// it on purpose. When another top-level window has it, such as a prompt the menu opened, wait
        /// for the host to hand the pane the keyboard again when that window closes.</summary>
        /// <param name="savedUsable">The saved window is known, still exists, and still belongs to the
        /// pane's own top-level window.</param>
        internal static MenuKeyboardReturn AfterMenus(bool savedUsable, bool focusInPane, bool focusInHostWindow)
        {
            if (focusInPane) return savedUsable ? MenuKeyboardReturn.GiveBack : MenuKeyboardReturn.GiveToHost;
            if (focusInHostWindow) return MenuKeyboardReturn.Leave;
            return savedUsable ? MenuKeyboardReturn.GiveBackOnReturn : MenuKeyboardReturn.Leave;
        }

        /// <summary>Whether a loan ends when the pending menus are counted: it was taken, and none of the
        /// menus it was taken for is still open.</summary>
        internal static bool LoanEnds(bool borrowed, int menusStillOpen)
        {
            return borrowed && menusStillOpen == 0;
        }

        /// <summary>Whether a posted hand-back after a prompt still runs. Only if it is still the one
        /// pending, which <see cref="Forget"/> clears, so the search box or the jump-to-pane key keeps
        /// the keyboard it just gave the pane; only with no new loan, while the pane has the keyboard,
        /// and to a window that is still usable.</summary>
        internal static bool HandBackRuns(IntPtr pending, IntPtr target, bool borrowed, bool focusInPane, bool targetUsable)
        {
            return target != IntPtr.Zero && pending == target && !borrowed && focusInPane && targetUsable;
        }

        /// <summary>The window a prompt's close will hand the keyboard back to, or zero.</summary>
        internal IntPtr PendingReturn { get { return _onReturn; } }

        internal void ExpectReturn(IntPtr saved) { _onReturn = saved; }

        /// <summary>The menu WPF will open for a right-click on <paramref name="source"/>: that of the
        /// first element up the tree with an enabled menu, which is how WPF picks its target as
        /// ContextMenuOpening routes up. A guess that misses only means no loan, as before #321.</summary>
        internal static ContextMenu MenuFor(DependencyObject source)
        {
            var d = source;
            while (d != null)
            {
                var menu = ContextMenuService.GetContextMenu(d);
                if (menu != null && ContextMenuService.GetIsEnabled(d))
                {
                    var ui = d as UIElement;
                    if (ui == null || ui.IsEnabled || ContextMenuService.GetShowOnDisabled(d)) return menu;
                }
                if (d is SidebarControl) return null;
                d = (d is Visual ? VisualTreeHelper.GetParent(d) : null) ?? LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        /// <summary>Call just before <paramref name="menu"/> opens. Safe to call again for a menu that is
        /// already open or already tracked, which a right-click inside an open menu does.</summary>
        internal void BeforeOpen(ContextMenu menu)
        {
            if (menu == null || menu.IsOpen || _menus.Contains(menu)) return;
            try
            {
                IntPtr pane = PaneHandle();
                if (pane == IntPtr.Zero) return;
                bool inside = (NM.GetWindowLongPtr(pane, NM.GWL_STYLE).ToInt64() & NM.WS_CHILD) != 0;
                IntPtr focus = HostFocus(pane);
                if (!ShouldBorrow(inside, _borrowed, InPane(pane, focus))) return;
                if (!_borrowed)
                {
                    _onReturn = IntPtr.Zero;
                    // Not FocusHostWindow, which ends any loan: this is the loan.
                    if (!SidebarControl.GiveKeyboardTo(pane)) return;
                    _saved = InRoot(pane, focus) ? focus : IntPtr.Zero;
                    _borrowed = true;
                }
                _menus.Add(menu);
                menu.Closed += OnMenuClosed;
                PostSettle();
            }
            catch (Exception ex) { Log.Error("lend the pane the keyboard for a menu", ex); }
        }

        /// <summary>The pane is taking the keyboard on purpose, for its search box or the jump-to-pane
        /// key: end the loan and any pending hand-back, so neither gives the keyboard away afterwards.</summary>
        internal void Forget()
        {
            _onReturn = IntPtr.Zero;
            _saved = IntPtr.Zero;
            _borrowed = false;
            foreach (var m in _menus) m.Closed -= OnMenuClosed;
            _menus.Clear();
        }

        /// <summary>The pane's window received WM_SETFOCUS. When a prompt opened from a menu has closed
        /// and the host handed the keyboard to the pane, pass it on to the window that had it before
        /// the menu.</summary>
        internal void OnPaneFocused()
        {
            if (_onReturn == IntPtr.Zero || _borrowed) return;
            IntPtr target = _onReturn;
            // Left pending until the posted call runs, so a Forget in between cancels it.
            _pane.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    IntPtr pane = PaneHandle();
                    bool runs = pane != IntPtr.Zero && HandBackRuns(_onReturn, target, _borrowed,
                        InPane(pane, HostFocus(pane)), NM.IsWindow(target) && InRoot(pane, target));
                    if (_onReturn == target) _onReturn = IntPtr.Zero;
                    if (runs) SidebarControl.GiveKeyboardTo(target);
                }
                catch (Exception ex) { Log.Error("give the keyboard back after a prompt", ex); }
            }), DispatcherPriority.Input);
        }

        private void OnMenuClosed(object sender, RoutedEventArgs e)
        {
            var menu = sender as ContextMenu;
            if (menu != null) { menu.Closed -= OnMenuClosed; _menus.Remove(menu); }
            PostSettle();
        }

        // Input priority runs after the synchronous open that follows ContextMenuOpening, so a menu that
        // was going to open is open by then.
        private void PostSettle()
        {
            if (_settlePosted) return;
            _settlePosted = true;
            _pane.Dispatcher.BeginInvoke(new Action(Settle), DispatcherPriority.Input);
        }

        private void Settle()
        {
            _settlePosted = false;
            for (int i = _menus.Count - 1; i >= 0; i--)
            {
                if (_menus[i].IsOpen) continue;
                _menus[i].Closed -= OnMenuClosed;   // cancelled, or no menu for that spot
                _menus.RemoveAt(i);
            }
            if (!LoanEnds(_borrowed, _menus.Count)) return;

            IntPtr saved = _saved;
            _saved = IntPtr.Zero;
            _borrowed = false;
            try
            {
                IntPtr pane = PaneHandle();
                if (pane == IntPtr.Zero) return;
                IntPtr focus = HostFocus(pane);
                bool savedUsable = saved != IntPtr.Zero && NM.IsWindow(saved) && InRoot(pane, saved);
                switch (AfterMenus(savedUsable, InPane(pane, focus), InRoot(pane, focus)))
                {
                    case MenuKeyboardReturn.GiveBack: SidebarControl.GiveKeyboardTo(saved); break;
                    case MenuKeyboardReturn.GiveToHost: SidebarControl.GiveKeyboardTo(NM.GetAncestor(pane, NM.GA_ROOT)); break;
                    case MenuKeyboardReturn.GiveBackOnReturn: ExpectReturn(saved); break;
                }
            }
            catch (Exception ex) { Log.Error("give the keyboard back after a menu", ex); }
        }

        private IntPtr PaneHandle()
        {
            var src = PresentationSource.FromVisual(_pane) as HwndSource;
            return src == null ? IntPtr.Zero : src.Handle;
        }

        private static bool InPane(IntPtr pane, IntPtr focus)
        {
            return focus != IntPtr.Zero && (focus == pane || NM.IsChild(pane, focus));
        }

        // Inside the pane's own top-level window: Explorer's window or the dialog, never another one.
        private static bool InRoot(IntPtr pane, IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr root = NM.GetAncestor(pane, NM.GA_ROOT);
            return root != IntPtr.Zero && (hwnd == root || NM.IsChild(root, hwnd));
        }

        // The focused window on the host's own GUI thread. The pane's thread shares that input queue in
        // inside mode, but asking the host's thread says what the host sees, whatever the attachment.
        private static IntPtr HostFocus(IntPtr pane)
        {
            IntPtr host = NM.GetParent(pane);
            if (host == IntPtr.Zero) return IntPtr.Zero;
            uint pid;
            uint thread = NM.GetWindowThreadProcessId(host, out pid);
            if (thread == 0) return IntPtr.Zero;
            var info = new NM.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(NM.GUITHREADINFO)) };
            return NM.GetGUIThreadInfo(thread, ref info) ? info.hwndFocus : IntPtr.Zero;
        }
    }
}
