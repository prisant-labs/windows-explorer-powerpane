using System;

namespace PowerPane.Interop
{
    /// <summary>
    /// Opens a folder in a new window when Explorer does not list the window its click was meant for. An
    /// Explorer window in a second process stays open when the main one restarts, but the new Explorer
    /// never lists it, so no click in its pane could land and nothing said so
    /// (prisant-labs/windows-explorer-powerpane#373).
    ///
    /// The window stays unlisted, so every later click in it ends here too. A repeat of the last one opens
    /// nothing, or a double click would open two windows. Used on the navigation lane only, so it has no
    /// lock.
    /// </summary>
    internal sealed class NewWindowFallback
    {
        /// <summary>A click on the same folder in the same window opens no other window until this long
        /// after the last one opened.</summary>
        internal const long RepeatMs = 5000;

        private readonly Func<string, bool> _open;
        private readonly Func<long> _nowMs;
        private readonly Action<string> _log;

        // The last window opened from here. _path is null until there is one, because _openedMs has no value
        // that could stand for "never".
        private IntPtr _target;
        private string _path;
        private long _openedMs;

        /// <param name="open">Opens a folder in a new window, and returns false when that failed.</param>
        /// <param name="nowMs">The clock that also timed the clicks.</param>
        /// <param name="log">Writes one line.</param>
        public NewWindowFallback(Func<string, bool> open, Func<long> nowMs, Action<string> log)
        {
            _open = open;
            _nowMs = nowMs;
            _log = log;
        }

        /// <summary>Acts on Missing only. In every other case the folder is on screen, the user closed the
        /// window, or nothing shows that the window cannot be reached, and a new one would be a
        /// surprise.</summary>
        public void After(NavigateOutcome outcome, IntPtr target, string path, long clickedMs)
        {
            if (outcome != NavigateOutcome.Missing) return;
            bool same = _path != null && target == _target && string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
            if (IsRepeat(same, clickedMs, _openedMs))
            {
                _log("a new window for '" + path + "' was opened a moment ago, so this click opened no other.");
                return;
            }
            // A failed start is not remembered, so the next click tries again.
            if (!_open(path)) return;
            _target = target;
            _path = path;
            _openedMs = _nowMs();
            _log("opened '" + path + "' in a new window instead.");
        }

        /// <summary>Compares the time of the click, not the time its job ran. Clicks queued behind a slow
        /// Explorer were made before the window opened, so they are repeats however long the queue
        /// took.</summary>
        internal static bool IsRepeat(bool sameTargetAndPath, long clickedMs, long openedMs)
        {
            return sameTargetAndPath && clickedMs - openedMs < RepeatMs;
        }
    }
}
