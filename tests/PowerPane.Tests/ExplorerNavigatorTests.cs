using NUnit.Framework;
using PowerPane.Interop;

namespace PowerPane.Tests
{
    /// <summary>
    /// Covers PickActiveTab, the pure choice ExplorerNavigator makes when several shell windows share
    /// one top-level HWND because the Explorer window has Windows 11 tabs (#35). The handles are
    /// invented numbers; no Explorer window is needed.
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
    }
}
