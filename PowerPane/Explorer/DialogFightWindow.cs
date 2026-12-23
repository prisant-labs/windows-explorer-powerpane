namespace PowerPane.Explorer
{
    /// <summary>
    /// The count rule of the inside pane in a file dialog: a dialog that makes DialogInsidePane do its
    /// layout again and again in a short time owns that layout, and goes to the beside follower. The
    /// rule and its numbers live here. It touches no window and takes the time as an argument, so it
    /// can be tested at any tick count (#376).
    /// </summary>
    internal sealed class DialogFightWindow
    {
        internal const int WindowMs = 1500;
        internal const int MaxPasses = 12;

        private bool _open;   // false until the first pass: no tick value can stand for "never"
        private int _start;   // the tick of the pass that began the current window

        /// <summary>Passes counted in the current window.</summary>
        public int Passes { get; private set; }

        /// <summary>Count one relayout pass made at tick <paramref name="now"/>. True: hand the dialog
        /// over.</summary>
        public bool Note(int now, int putBack, bool sizeChanged, int width, int height)
        {
            // Environment.TickCount is negative for every other 24.9 days that Windows runs, and wraps.
            // Only the time since the window began means anything, and an age below zero is a window
            // too old to measure.
            int elapsed = unchecked(now - _start);
            if (!_open || elapsed < 0 || elapsed > WindowMs) Restart(now);
            return ++Passes > MaxPasses;
        }

        private void Restart(int now)
        {
            _open = true;
            _start = now;
            Passes = 0;
        }
    }
}
