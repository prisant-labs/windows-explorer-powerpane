using System;
using System.Collections.Generic;

namespace PowerPane.Explorer
{
    /// <summary>What one window of the count rule has seen, for the hand-off line. Numbers only.</summary>
    internal struct DialogFightTotals
    {
        public int Passes;   // passes that put a control back
        public int PutBack;  // controls put back, over all passes
        public int Most;     // the most controls one pass put back
        public int Sized;    // passes that saw the dialog's size change
        public int SpanMs;   // time since the window began
        public int MinWidth, MinHeight, MaxWidth, MaxHeight; // smallest and largest outer size

        /// <summary>One size for both ends, for a hand-off that did not watch the dialog change.</summary>
        public void SetSize(int width, int height)
        {
            MinWidth = MaxWidth = width;
            MinHeight = MaxHeight = height;
        }
    }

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
        private DialogFightTotals _totals;
        private readonly HashSet<IntPtr> _placed = new HashSet<IntPtr>(); // controls seen at their places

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
            if (!Running(now)) Restart(now, width, height);
            Track(putBack, sizeChanged, width, height);
            return putBack > 0 && _totals.Passes > MaxPasses;
        }

        /// <summary>The totals of the window that is running at <paramref name="now"/>, or zeros when the
        /// last one is over. A hand-off that did not come from the count reads them.</summary>
        public DialogFightTotals Current(int now)
        {
            if (!Running(now)) return new DialogFightTotals();
            var totals = _totals;
            totals.SpanMs = unchecked(now - _start);
            return totals;
        }

        private bool Running(int now)
        {
            // Environment.TickCount is negative for every other 24.9 days that Windows runs, and wraps.
            // Only the time since the window began means anything, and an age below zero is a window
            // too old to measure.
            int elapsed = unchecked(now - _start);
            return _open && elapsed >= 0 && elapsed <= WindowMs;
        }

        private void Restart(int now, int width, int height)
        {
            _open = true;
            _start = now;
            _totals = new DialogFightTotals();
            _totals.SetSize(width, height);
        }

        private void Track(int putBack, bool sizeChanged, int width, int height)
        {
            if (putBack > 0) _totals.Passes++;
            _totals.PutBack += putBack;
            _totals.Most = Math.Max(_totals.Most, putBack);
            if (sizeChanged) _totals.Sized++;
            _totals.MinWidth = Math.Min(_totals.MinWidth, width);
            _totals.MinHeight = Math.Min(_totals.MinHeight, height);
            _totals.MaxWidth = Math.Max(_totals.MaxWidth, width);
            _totals.MaxHeight = Math.Max(_totals.MaxHeight, height);
        }
    }
}
