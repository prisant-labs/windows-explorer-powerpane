using System;
using System.Collections.Generic;

namespace PowerPane.Explorer
{
    /// <summary>
    /// The count rule of the inside pane in a file dialog: a dialog that keeps undoing the shift of its
    /// controls, in many passes within a short time, owns its layout and goes to the beside follower.
    /// Only a control that had reached its place and is found elsewhere counts. A dialog that is new, or
    /// is being dragged, gets many passes that put nothing back (#376). The rule, its numbers and the
    /// set of placed controls live here. It touches no window and takes the time as an argument, so it
    /// can be tested at any tick count.
    /// </summary>
    internal sealed class DialogFightWindow
    {
        internal const int WindowMs = 1500;
        internal const int MaxPasses = 12;

        private bool _open;   // false until the first pass: no tick value can stand for "never"
        private int _start;   // the tick of the pass that began the current window
        private readonly HashSet<IntPtr> _placed = new HashSet<IntPtr>(); // controls seen at their places

        /// <summary>Passes in the current window that put a control back.</summary>
        public int Passes { get; private set; }

        /// <summary>Record what a pass saw of one control. True when the control had reached its place
        /// and is found elsewhere, so this pass has to put it back. A control seen for the first time,
        /// such as one the dialog builds late, and one that never takes its place are no fight. Nothing
        /// takes one control out again: one that was placed once and then refuses its place keeps
        /// counting.</summary>
        public bool Observe(IntPtr control, bool atPlace)
        {
            if (atPlace) { _placed.Add(control); return false; }
            return _placed.Contains(control);
        }

        /// <summary>Forget which controls reached their places, because the places are recorded anew.
        /// </summary>
        public void ForgetPlaced() { _placed.Clear(); }

        /// <summary>Count one relayout pass made at tick <paramref name="now"/>, which put
        /// <paramref name="putBack"/> controls back. True: hand the dialog over.</summary>
        public bool Note(int now, int putBack, bool sizeChanged, int width, int height)
        {
            // Environment.TickCount is negative for every other 24.9 days that Windows runs, and wraps.
            // Only the time since the window began means anything, and an age below zero is a window
            // too old to measure.
            int elapsed = unchecked(now - _start);
            if (!_open || elapsed < 0 || elapsed > WindowMs) Restart(now);
            return putBack > 0 && ++Passes > MaxPasses;
        }

        private void Restart(int now)
        {
            _open = true;
            _start = now;
            Passes = 0;
        }
    }
}
