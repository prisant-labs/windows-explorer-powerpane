using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using PowerPane.Interop;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers PickActiveTab, the pure choice ExplorerNavigator makes when several shell windows share
    /// one top-level HWND because the Explorer window has Windows 11 tabs (#35), and the rule for
    /// calling a window missing from Explorer's list (#373). The handles are invented numbers and the
    /// list is a plain object; no Explorer window is needed.
    /// </summary>
    [TestFixture]
    public class ExplorerNavigatorTests
    {
        [Test]
        public void PickActiveTab_ActiveTabIsNotFirst_PicksTheActiveTab()
        {
            // The bug: the second tab was in front, but the first entry was navigated.
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0x100, 0x200, 0x300 }, 0x200), Is.EqualTo(1));
        }

        [Test]
        public void PickActiveTab_ActiveTabIsLast_PicksTheLast()
        {
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0x100, 0x200, 0x300 }, 0x300), Is.EqualTo(2));
        }

        [Test]
        public void HasAtMostOneTab_NoSecondTab_StopsAtFirstMatch()
        {
            // A single-tab window, or a Windows 10 window, needs only the first matching entry (#40).
            Assert.That(ExplorerNavigator.HasAtMostOneTab(0), Is.True);
        }

        [Test]
        public void HasAtMostOneTab_SecondTabPresent_ReadsTheWholeList()
        {
            Assert.That(ExplorerNavigator.HasAtMostOneTab(0x200), Is.False);
        }

        [Test]
        public void PickActiveTab_SingleWindow_PicksIt()
        {
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0x100 }, 0x100), Is.EqualTo(0));
        }

        [Test]
        public void PickActiveTab_ActiveTabUnknown_FallsBackToFirst()
        {
            // FindWindowEx found no ShellTabWindowClass child, for example while a tab is closing.
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0x100, 0x200 }, 0), Is.EqualTo(0));
        }

        [Test]
        public void PickActiveTab_NoTabMatches_FallsBackToFirst()
        {
            // The active tab opened after the shell windows were listed.
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0x100, 0x200 }, 0x999), Is.EqualTo(0));
        }

        [Test]
        public void PickActiveTab_EveryTabLookupFailed_FallsBackToFirst()
        {
            // A failed IShellBrowser lookup reports 0, which must never match a real active tab.
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0, 0 }, 0x200), Is.EqualTo(0));
        }

        [Test]
        public void PickActiveTab_OneTabLookupFailed_StillFindsTheActiveTab()
        {
            Assert.That(ExplorerNavigator.PickActiveTab(new long[] { 0, 0x200 }, 0x200), Is.EqualTo(1));
        }

        [Test]
        public void PickActiveTab_EmptyOrNull_ReturnsMinusOne()
        {
            Assert.That(ExplorerNavigator.PickActiveTab(new long[0], 0x100), Is.EqualTo(-1));
            Assert.That(ExplorerNavigator.PickActiveTab(null, 0x100), Is.EqualTo(-1));
        }

        // PickTabByTitle (#349): Explorer did not always keep the active tab's window on top, so the
        // window title, which names the active tab first, picks it instead.

        // ChooseFrontTab (#357): the layout code reads the front tab from window handles alone.
        [Test]
        public void ChooseFrontTab_SingleTab_ReturnsIt()
        {
            bool fellBack;
            Assert.That(ExplorerNavigator.ChooseFrontTab(new long[] { 7 }, new[] { "Docs" }, "Other - File Explorer", out fellBack), Is.EqualTo(7));
            Assert.That(fellBack, Is.False);
        }

        [Test]
        public void ChooseFrontTab_TitleNamesBackgroundTab_ReturnsThatTab()
        {
            bool fellBack;
            long pick = ExplorerNavigator.ChooseFrontTab(new long[] { 1, 2 }, new[] { "Docs", "Photos" },
                "Photos and 1 more tab - File Explorer", out fellBack);
            Assert.That(pick, Is.EqualTo(2));
            Assert.That(fellBack, Is.False);
        }

        [Test]
        public void ChooseFrontTab_NoOrAmbiguousMatch_FallsBackToFirst()
        {
            bool fellBack;
            Assert.That(ExplorerNavigator.ChooseFrontTab(new long[] { 1, 2 }, new[] { "Docs", "Photos" },
                "Music and 1 more tab - File Explorer", out fellBack), Is.EqualTo(1));
            Assert.That(fellBack, Is.True);
            Assert.That(ExplorerNavigator.ChooseFrontTab(new long[] { 1, 2 }, new[] { "Reports", "Reports Archive" },
                "Reports Archive and 1 more tab - File Explorer", out fellBack), Is.EqualTo(1));
            Assert.That(fellBack, Is.True);
        }

        [Test]
        public void ChooseFrontTab_EmptyList_ReturnsZero()
        {
            bool fellBack;
            Assert.That(ExplorerNavigator.ChooseFrontTab(new long[0], new string[0], "x", out fellBack), Is.EqualTo(0));
        }

        [Test]
        public void PickTabByTitle_ActiveTabIsNotOnTop_PicksTheTabTheTitleNames()
        {
            // The live case: the background tab was first in z-order.
            var names = new[] { "Reports", "Photos" };
            Assert.That(ExplorerNavigator.PickTabByTitle("Photos and 1 more tab - File Explorer", names), Is.EqualTo(1));
        }

        [Test]
        public void PickTabByTitle_OneNameStartsAnother_OnlyTheTitleItStartsDecides()
        {
            var names = new[] { "Reports", "Reports Archive" };
            // "Reports Archive and 1 more tab" starts with both names, so the title cannot decide.
            Assert.That(ExplorerNavigator.PickTabByTitle("Reports Archive and 1 more tab - File Explorer", names), Is.EqualTo(-1));
            Assert.That(ExplorerNavigator.PickTabByTitle("Reports and 1 more tab - File Explorer", names), Is.EqualTo(0));
        }

        [Test]
        public void PickTabByTitle_LongerNameReadsLikeTheTitle_ReturnsNoChoice()
        {
            // Review of #350: with "Reports" active, the title also starts with the background tab
            // "Reports and", so taking the longer name would pick the wrong tab.
            var names = new[] { "Reports and", "Reports" };
            Assert.That(ExplorerNavigator.PickTabByTitle("Reports and 1 more tab - File Explorer", names), Is.EqualTo(-1));
        }

        [Test]
        public void PickTabByTitle_TwoTabsShareTheName_ReturnsNoChoice()
        {
            // Two tabs showing folders with one name cannot be told apart from the title.
            var names = new[] { "Docs", "Reports", "Docs" };
            Assert.That(ExplorerNavigator.PickTabByTitle("Docs and 2 more tabs - File Explorer", names), Is.EqualTo(-1));
        }

        [Test]
        public void PickTabByTitle_TitleNamesNoTab_ReturnsNoChoice()
        {
            // For example a full path in the title bar, or a title format that puts the count first.
            var names = new[] { "Reports", "Photos" };
            Assert.That(ExplorerNavigator.PickTabByTitle(@"C:\Demo\Photos and 1 more tab - File Explorer", names), Is.EqualTo(-1));
        }

        [Test]
        public void PickTabByTitle_MatchIsCaseSensitive()
        {
            var names = new[] { "photos", "Photos" };
            Assert.That(ExplorerNavigator.PickTabByTitle("Photos and 1 more tab - File Explorer", names), Is.EqualTo(1));
        }

        [Test]
        public void PickTabByTitle_EmptyInputs_ReturnNoChoice()
        {
            var names = new[] { "", null, "Reports" };
            Assert.That(ExplorerNavigator.PickTabByTitle("Photos - File Explorer", names), Is.EqualTo(-1));
            Assert.That(ExplorerNavigator.PickTabByTitle("", names), Is.EqualTo(-1));
            Assert.That(ExplorerNavigator.PickTabByTitle(null, names), Is.EqualTo(-1));
            Assert.That(ExplorerNavigator.PickTabByTitle("Reports", null), Is.EqualTo(-1));
        }

        // ---- the list of Explorer windows (#373) ----------------------------

        private const long Target = 0x900;
        private const int NoSuchMember = unchecked((int)0x80020003), NoSuchName = unchecked((int)0x80020006);
        private const int ServerGone = unchecked((int)0x800706BA);
        private const int CallRejected = unchecked((int)0x80010001), RetryLater = unchecked((int)0x8001010A);

        /// <summary>Stands in for Shell.Application's Windows(). The navigator calls it by member name, as
        /// it calls the COM object, so public members are enough.</summary>
        public sealed class FakeList
        {
            private readonly Func<object>[] _entries;
            private readonly Queue<Func<object>> _counts = new Queue<Func<object>>();
            public FakeList(params Func<object>[] entries) { _entries = entries; }
            /// <summary>What Count answers, one call after the other. Without it, the number of entries.</summary>
            public FakeList Counts(params Func<object>[] counts) { foreach (var c in counts) _counts.Enqueue(c); return this; }
            public int ItemCalls;
            public object Count { get { return _counts.Count > 0 ? _counts.Dequeue()() : _entries.Length; } }
            public object Item(int index) { ItemCalls++; return _entries[index](); }
        }

        public sealed class FakeWindow
        {
            private readonly Func<object> _hwnd;
            public FakeWindow(Func<object> hwnd) { _hwnd = hwnd; }
            public object HWND { get { return _hwnd(); } }
        }

        /// <summary>A program in the list that is not an Explorer window, and has no HWND.</summary>
        public sealed class FakeOtherProgram { }

        private static Func<object> Window(long hwnd) { return () => new FakeWindow(() => hwnd); }
        private static Func<object> WindowThatThrows(Exception ex) { return () => new FakeWindow(Throws(ex)); }
        private static Func<object> Throws(Exception ex) { return () => { throw ex; }; }
        private static COMException Com(int hresult) { return new COMException("sample", hresult); }

        private static ListRead Read(FakeList list, out List<object> matches, bool firstMatchWins = true)
        {
            matches = new List<object>();
            return ExplorerNavigator.ReadMatches(list, Target, firstMatchWins, matches);
        }

        private static bool IsComplete(FakeList list)
        {
            List<object> matches;
            var read = Read(list, out matches);
            Assert.That(matches, Is.Empty);
            return read.Complete;
        }

        [Test]
        public void ReadMatches_TargetAbsent_IsComplete()
        {
            List<object> matches;
            var read = Read(new FakeList(Window(0x100), Window(0x200)), out matches);
            Assert.That(read.Complete, Is.True);
            Assert.That(read.Entries, Is.EqualTo(2));
            Assert.That(read.Unreadable, Is.EqualTo(0));
            Assert.That(read.Unanswered, Is.EqualTo(0));
            Assert.That(matches, Is.Empty);

            // What the Sandbox showed after the taskbar's process was stopped: a real answer of no windows.
            Assert.That(IsComplete(new FakeList()), Is.True);
        }

        [Test]
        public void ReadMatches_IncompleteCases()
        {
            var ok = Window(0x100);
            Assert.That(IsComplete(new FakeList(ok, Throws(new InvalidOperationException("sample")))), Is.False, "Item failed");
            Assert.That(IsComplete(new FakeList(ok, () => null)), Is.False, "null entry");
            Assert.That(IsComplete(new FakeList(ok, Window(0))), Is.False, "handle 0, not registered yet");
            Assert.That(IsComplete(new FakeList(ok, () => new FakeWindow(() => null))), Is.False, "null handle");
            Assert.That(IsComplete(new FakeList(ok, WindowThatThrows(Com(CallRejected)))), Is.False, "Explorer rejected the call");
            Assert.That(IsComplete(new FakeList(ok, WindowThatThrows(Com(RetryLater)))), Is.False, "Explorer said try later");

            // The second answer is 0, so a reader that took the failed first one for 0 would see the two agree.
            Assert.That(IsComplete(new FakeList(ok).Counts(Throws(Com(ServerGone)), () => 0)), Is.False, "Count failed");
            Assert.That(IsComplete(new FakeList(ok).Counts(() => null, () => 0)), Is.False, "Count gave nothing");
            Assert.That(IsComplete(new FakeList(ok).Counts(() => "many", () => 0)), Is.False, "Count gave no number");
            Assert.That(IsComplete(new FakeList(ok).Counts(() => 1, () => 0)), Is.False, "a window closed during the read");
            Assert.That(IsComplete(new FakeList(ok).Counts(() => 1, () => 2)), Is.False, "a window opened during the read");
            Assert.That(IsComplete(new FakeList(ok).Counts(() => 1, Throws(Com(ServerGone)))), Is.False, "the second Count failed");
        }

        [Test]
        public void ReadMatches_CountsUnreadableEntries_AndReadsOn()
        {
            // An entry that cannot be read must not hide the target behind it.
            List<object> matches;
            var read = Read(new FakeList(() => null, Window(0), Window(Target)), out matches);
            Assert.That(matches.Count, Is.EqualTo(1));
            Assert.That(read.Unreadable, Is.EqualTo(2));
            Assert.That(read.Entries, Is.EqualTo(3));
        }

        [Test]
        public void ReadMatches_OneTabStopsAtTheFirstMatch_SeveralTabsReadThemAll()
        {
            List<object> matches;
            var list = new FakeList(Window(0x100), Window(Target), Window(Target), Window(0x200));
            Read(list, out matches);
            Assert.That(matches.Count, Is.EqualTo(1));
            Assert.That(list.ItemCalls, Is.EqualTo(2));

            Read(list, out matches, firstMatchWins: false);
            Assert.That(matches.Count, Is.EqualTo(2));
        }

        [Test]
        public void SettlesEntry_KnownErrors()
        {
            // No such member: the entry is not an Explorer window.
            foreach (int hresult in new[] { NoSuchMember, NoSuchName })
                Assert.That(ExplorerNavigator.SettlesEntry(Com(hresult)), Is.True, hresult.ToString("X"));
            Assert.That(ExplorerNavigator.SettlesEntry(new MissingMemberException("sample")), Is.True);
            Assert.That(ExplorerNavigator.SettlesEntry(new MissingMethodException("sample")), Is.True);

            // Its server is gone: a dead entry cannot be the live target.
            foreach (uint hresult in new[] { 0x800706BA, 0x80010108, 0x80010007, 0x80010012, 0x800401FD })
                Assert.That(ExplorerNavigator.SettlesEntry(Com(unchecked((int)hresult))), Is.True, hresult.ToString("X"));

            // A late-bound call wraps the COM error.
            Assert.That(ExplorerNavigator.SettlesEntry(new System.Reflection.TargetInvocationException(Com(ServerGone))), Is.True);

            // A busy Explorer, or an error nobody has seen, says nothing about the entry.
            foreach (int hresult in new[] { CallRejected, RetryLater, unchecked((int)0x80004005) })
                Assert.That(ExplorerNavigator.SettlesEntry(Com(hresult)), Is.False, hresult.ToString("X"));
            Assert.That(ExplorerNavigator.SettlesEntry(new InvalidOperationException("sample")), Is.False);

            // The same through a whole read. One permanently odd entry must not keep every list incomplete.
            Assert.That(IsComplete(new FakeList(Window(0x100), () => new FakeOtherProgram())), Is.True, "no HWND member");
            Assert.That(IsComplete(new FakeList(Window(0x100), WindowThatThrows(Com(NoSuchMember)))), Is.True, "no such member");
            Assert.That(IsComplete(new FakeList(Window(0x100), WindowThatThrows(Com(ServerGone)))), Is.True, "server gone");
        }

        [Test]
        public void ReadMatches_ServerGoneFromItem_IsIncomplete()
        {
            // From Item, the same errors mean that the list itself has gone.
            foreach (int hresult in new[] { ServerGone, NoSuchMember })
            {
                List<object> matches;
                var read = Read(new FakeList(Throws(Com(hresult)), Throws(Com(hresult))), out matches);
                Assert.That(read.Complete, Is.False, hresult.ToString("X"));
                Assert.That(read.Unreadable, Is.EqualTo(2));
            }
        }

        [Test]
        public void IsProvenMissing_NeedsTwoReads()
        {
            Assert.That(ExplorerNavigator.IsProvenMissing(0), Is.False);
            Assert.That(ExplorerNavigator.IsProvenMissing(1), Is.False);
            Assert.That(ExplorerNavigator.IsProvenMissing(2), Is.True);
        }

        private static readonly ListRead Complete = new ListRead { Complete = true, Entries = 1 };
        private static readonly ListRead Incomplete = new ListRead { Entries = 1, Unreadable = 1 };

        /// <summary>Runs the loop over the given reads and returns "outcome, reads, waits". matchOn is the
        /// read that finds the window, counted from 1, or 0 for none.</summary>
        private static string Find(ListRead[] reads, int matchOn = 0, bool canNavigate = true)
        {
            int read = 0, waits = 0, checks = 0;
            var outcome = ExplorerNavigator.FindWithRetry(
                () => reads[read++],
                () => matchOn > 0 && read >= matchOn,
                () => { waits++; Assert.That(read, Is.EqualTo(waits), "one wait after each read that is followed by another"); },
                () => { checks++; return canNavigate; });
            Assert.That(checks, Is.EqualTo(outcome == NavigateOutcome.Missing || outcome == NavigateOutcome.Closed ? 1 : 0));
            return outcome + ", " + read + ", " + waits;
        }

        [Test]
        public void FindWithRetry_Cases()
        {
            Assert.That(Find(new[] { Incomplete }, matchOn: 1), Is.EqualTo("Done, 1, 0"), "the common click waits for nothing");
            Assert.That(Find(new[] { Complete, Incomplete }, matchOn: 2), Is.EqualTo("Done, 2, 1"), "listed late");
            Assert.That(Find(new[] { Complete, Complete }, matchOn: 2), Is.EqualTo("Done, 2, 1"), "a match wins over the second complete read");
            Assert.That(Find(new[] { Incomplete, Complete, Complete }, matchOn: 3), Is.EqualTo("Done, 3, 2"));

            Assert.That(Find(new[] { Complete, Complete }), Is.EqualTo("Missing, 2, 1"));
            Assert.That(Find(new[] { Incomplete, Complete, Complete }), Is.EqualTo("Missing, 3, 2"));
            Assert.That(Find(new[] { Complete, Incomplete, Complete }), Is.EqualTo("Missing, 3, 2"));

            Assert.That(Find(new[] { Complete, Incomplete, Incomplete }), Is.EqualTo("Incomplete, 3, 2"), "one complete read proves nothing");
            Assert.That(Find(new[] { Incomplete, Incomplete, Incomplete }), Is.EqualTo("Incomplete, 3, 2"));

            // A closing window can leave the list before its handle dies.
            Assert.That(Find(new[] { Complete, Complete }, canNavigate: false), Is.EqualTo("Closed, 2, 1"));
        }

        [Test]
        public void FindWithRetry_ListWentAway_IsIncomplete()
        {
            // Explorer's list died: every Item says that its server is gone. That is no proof of a missing window.
            var list = new FakeList(Throws(Com(ServerGone)), Throws(Com(ServerGone)));
            var matches = new List<object>();
            var outcome = ExplorerNavigator.FindWithRetry(
                () => ExplorerNavigator.ReadMatches(list, Target, true, matches),
                () => matches.Count > 0, () => { }, () => true);
            Assert.That(outcome, Is.EqualTo(NavigateOutcome.Incomplete));
            Assert.That(list.ItemCalls, Is.EqualTo(6), "three reads of two entries");
        }

        [Test]
        public void CanNavigate_RejectsGoneOrReusedHandle()
        {
            Assert.That(ExplorerNavigator.CanNavigate(true, "CabinetWClass"), Is.True);
            Assert.That(ExplorerNavigator.CanNavigate(true, "ExploreWClass"), Is.True);
            Assert.That(ExplorerNavigator.CanNavigate(false, "CabinetWClass"), Is.False);
            Assert.That(ExplorerNavigator.CanNavigate(false, null), Is.False);
            // Windows gives a dead window's handle to a new one, which may belong to any program.
            Assert.That(ExplorerNavigator.CanNavigate(true, "Notepad"), Is.False);
            Assert.That(ExplorerNavigator.CanNavigate(true, ""), Is.False);
        }

        [Test]
        public void Navigate_EmptyPath_IsRefused()
        {
            // Refused never opens a window, so a row without a path cannot start one.
            Assert.That(ExplorerNavigator.Navigate(IntPtr.Zero, ""), Is.EqualTo(NavigateOutcome.Refused));
            Assert.That(ExplorerNavigator.Navigate(IntPtr.Zero, null), Is.EqualTo(NavigateOutcome.Refused));
        }
    }
}
