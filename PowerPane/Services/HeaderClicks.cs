using System;
using System.Collections.Generic;
using PowerPane.Models;

namespace PowerPane.Services
{
    /// <summary>What a double-click on a tab or a group's name ends up doing (#368).</summary>
    internal enum HeaderClickOutcome { Nothing, Rename, Open, Close }

    /// <summary>
    /// The pure decisions behind the "Double-clicking a tab or group name" setting (#368). A name
    /// target is the label of a group with one tab, or a tab in a group's tab row. Nothing here
    /// touches a window, so every rule is unit-testable; <c>GroupSection</c> carries out the outcome.
    ///
    /// The default is Expand or collapse, chosen by the maintainer over keeping Rename, so the rename
    /// gesture from before this setting changes on update and Rename stays in each menu. Choices are
    /// stored as string ids, as click actions are, so a later choice never shifts a stored one. The
    /// default is stored as no value at all, so a settings file that never changed it gains no key.
    ///
    /// Tabs and group headers are not rows, so they do not go through <c>RowClick</c>.
    /// </summary>
    internal static class HeaderClicks
    {
        public const string Toggle = "toggle";
        public const string Rename = "rename";
        public const string None = "none";

        /// <summary>The choices in the order Settings lists them, the default first.</summary>
        public static readonly string[] Ids = { Toggle, Rename, None };

        public static string Label(string id)
        {
            switch (id)
            {
                case Rename: return "Rename";
                case None: return "Do nothing";
                default: return "Expand or collapse";
            }
        }

        public static IEnumerable<KeyValuePair<string, string>> Options()
        {
            foreach (var id in Ids) yield return new KeyValuePair<string, string>(id, Label(id));
        }

        public static bool IsKnown(string id)
        {
            return id == Toggle || id == Rename || id == None;
        }

        /// <summary>The choice in force: the stored id when it is one of the three, else the default.
        /// Read when a double-click happens, so a change in Settings applies to the next one.</summary>
        public static string Stored(AppSettings s)
        {
            var id = s != null ? s.HeaderDoubleClick : null;
            return IsKnown(id) ? id : Toggle;
        }

        /// <summary>Stores a choice. The default, or anything unknown, stores no value.</summary>
        public static void Set(AppSettings s, string id)
        {
            if (s == null) return;
            s.HeaderDoubleClick = IsKnown(id) && id != Toggle ? id : null;
        }

        /// <summary>Drops a stored value that is not a known choice, and the default's own id, so the
        /// next save writes no key for either.</summary>
        public static void Normalize(AppSettings s)
        {
            if (s == null || s.HeaderDoubleClick == null) return;
            if (!IsKnown(s.HeaderDoubleClick) || s.HeaderDoubleClick == Toggle) s.HeaderDoubleClick = null;
        }

        /// <summary>
        /// What a double-click does. <paramref name="openBeforeFirstClick"/> is the group's state when
        /// the first press landed, because the first click may already have changed it: a click on a
        /// tab in a collapsed group opens the group, and a slow pair on a header lets the header's
        /// timer toggle it. Expand or collapse therefore sets an absolute target, the opposite of that
        /// earlier state, and never flips whatever the state is now, so a fast pair and a slow pair end
        /// the same way.
        ///
        /// Do nothing differs by target. On a tab the first click has already selected it, so nothing
        /// more happens. On a header the second press stopped the single-click timer, so the pair must
        /// still toggle once, as one click would, or a double-click would do less than a click.
        /// </summary>
        public static HeaderClickOutcome Decide(string choice, bool openBeforeFirstClick, bool isTab)
        {
            switch (IsKnown(choice) ? choice : Toggle)
            {
                case Rename:
                    return HeaderClickOutcome.Rename;
                case None:
                    if (isTab) return HeaderClickOutcome.Nothing;
                    return openBeforeFirstClick ? HeaderClickOutcome.Close : HeaderClickOutcome.Open;
                default:
                    return openBeforeFirstClick ? HeaderClickOutcome.Close : HeaderClickOutcome.Open;
            }
        }

        /// <summary>The text of the menu entry, from the group's state when the menu opens.</summary>
        public static string MenuText(bool open) { return open ? "Collapse group" : "Expand group"; }

        /// <summary>Identifies what a press landed on: the kind of target, the profile's groups folder,
        /// the group folder and the tab folder. Two adjacent tabs, the same tab in another profile, or
        /// a tab and its group's header never share a key.</summary>
        public static string TargetKey(bool isTab, string root, string groupFolder, string tabFolder)
        {
            return (isTab ? "tab|" : "header|") + (root ?? string.Empty) + "|" + (groupFolder ?? string.Empty) + "|" +
                (isTab ? (tabFolder ?? string.Empty) : string.Empty);
        }
    }

    /// <summary>
    /// The one bounded gesture a group section remembers between the two presses of a double-click
    /// (#368). The first click on a tab rebuilds the section, so the second press lands on a new
    /// element with a new closure, and on an overflowing tab strip it could land on a different tab.
    /// A second press counts only when it names the same target as the first and arrives within the
    /// system double-click time; anything else is a first press. A drag forgets the gesture, so a
    /// press, a drag and a drop never run a double-click action. Times are milliseconds from
    /// <see cref="Environment.TickCount"/>, passed in so a test can choose them.
    /// </summary>
    internal sealed class PendingHeaderPress
    {
        private string _target;
        private int _at;
        private bool _openBefore;

        public bool IsArmed { get { return _target != null; } }

        /// <summary>Remembers a first press and the group's state before it.</summary>
        public void First(string target, int nowMs, bool openBefore)
        {
            _target = target;
            _at = nowMs;
            _openBefore = openBefore;
        }

        /// <summary>True when this press completes the remembered one. Either way the remembered
        /// press is used up, so a third press starts over.</summary>
        public bool TryMatch(string target, int nowMs, int doubleClickMs, out bool openBefore)
        {
            openBefore = _openBefore;
            bool match = _target != null && string.Equals(_target, target, StringComparison.OrdinalIgnoreCase) &&
                unchecked(nowMs - _at) >= 0 && unchecked(nowMs - _at) <= doubleClickMs;
            _target = null;
            return match;
        }

        public void Clear() { _target = null; }
    }
}
