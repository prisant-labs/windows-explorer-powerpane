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

        private int _start;

        /// <summary>Passes counted in the current window.</summary>
        public int Passes { get; private set; }

        /// <summary>Count one relayout pass made at tick <paramref name="now"/>. True: hand the dialog
        /// over.</summary>
        public bool Note(int now, int putBack, bool sizeChanged, int width, int height)
        {
            if (now - _start > WindowMs) { _start = now; Passes = 0; }
            return ++Passes > MaxPasses;
        }
    }
}
