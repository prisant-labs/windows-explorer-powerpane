using System;
using System.Threading;
using System.Windows.Controls;
using NUnit.Framework;
using PowerPane.UI;

namespace PowerPane.Tests
{
    /// <summary>An inside pane borrows the keyboard while its menu is open, so Escape reaches the menu
    /// (#321). These cover the decisions only: no window is shown and no focus moves.</summary>
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class MenuKeyboardBorrowTests
    {
        private static readonly IntPtr Saved = new IntPtr(0x1234);

        [Test]
        public void ShouldBorrow_OnlyForAnInsidePane()
        {
            Assert.That(MenuKeyboardBorrow.ShouldBorrow(insidePane: false, alreadyBorrowed: false, focusInPane: false), Is.False,
                "the desktop dock and the beside pane are top-level windows that take the keyboard themselves");
            Assert.That(MenuKeyboardBorrow.ShouldBorrow(insidePane: true, alreadyBorrowed: false, focusInPane: false), Is.True);
        }

        [Test]
        public void ShouldBorrow_NotWhenThePaneAlreadyHasTheKeyboard()
        {
            // The menu key on a row focused from the keyboard: nothing to save, nothing to give back.
            Assert.That(MenuKeyboardBorrow.ShouldBorrow(insidePane: true, alreadyBorrowed: false, focusInPane: true), Is.False);
        }

        [Test]
        public void ShouldBorrow_KeepsAnOpenLoanForTheNextMenu()
        {
            // Straight from one row's open menu to another's: the pane has the keyboard because of the
            // first loan, and the second menu must join it rather than be skipped.
            Assert.That(MenuKeyboardBorrow.ShouldBorrow(insidePane: true, alreadyBorrowed: true, focusInPane: true), Is.True);
        }

        [Test]
        public void AfterMenus_GivesBack_WhenThePaneStillHasTheKeyboard()
        {
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: true, focusInPane: true, focusInHostWindow: true),
                Is.EqualTo(MenuKeyboardReturn.GiveBack));
        }

        [Test]
        public void AfterMenus_Leaves_AClickIntoTheHost()
        {
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: true, focusInPane: false, focusInHostWindow: true),
                Is.EqualTo(MenuKeyboardReturn.Leave));
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: false, focusInPane: false, focusInHostWindow: true),
                Is.EqualTo(MenuKeyboardReturn.Leave));
        }

        [Test]
        public void AfterMenus_WaitsForAPromptToClose()
        {
            // A Rename prompt took the keyboard. The host remembers the pane as its focus and hands it
            // back when the prompt closes, and only then can the saved window have it again.
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: true, focusInPane: false, focusInHostWindow: false),
                Is.EqualTo(MenuKeyboardReturn.GiveBackOnReturn));
        }

        [Test]
        public void AfterMenus_HandsAStuckPaneToTheHostWindow_WhenTheSavedWindowIsUnusable()
        {
            // The saved control was destroyed (a navigation, an inline rename), never known, or belongs to
            // another top-level window: the host's own window picks a control rather than the keyboard
            // staying in the pane.
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: false, focusInPane: true, focusInHostWindow: true),
                Is.EqualTo(MenuKeyboardReturn.GiveToHost));
        }

        [Test]
        public void AfterMenus_NoPendingReturn_ToAnUnusableWindow()
        {
            Assert.That(MenuKeyboardBorrow.AfterMenus(savedUsable: false, focusInPane: false, focusInHostWindow: false),
                Is.EqualTo(MenuKeyboardReturn.Leave));
        }

        [Test]
        public void LoanEnds_OnlyWhenTakenAndNoMenuIsStillOpen()
        {
            Assert.That(MenuKeyboardBorrow.LoanEnds(borrowed: true, menusStillOpen: 0), Is.True);
            Assert.That(MenuKeyboardBorrow.LoanEnds(borrowed: true, menusStillOpen: 1), Is.False,
                "menu to menu: the second menu keeps the loan");
            Assert.That(MenuKeyboardBorrow.LoanEnds(borrowed: false, menusStillOpen: 0), Is.False,
                "a pane that already had the keyboard took no loan");
        }

        [Test]
        public void HandBackRuns_OnlyWhileStillPending()
        {
            Assert.That(MenuKeyboardBorrow.HandBackRuns(Saved, Saved, borrowed: false, focusInPane: true, targetUsable: true), Is.True);
            Assert.That(MenuKeyboardBorrow.HandBackRuns(IntPtr.Zero, Saved, borrowed: false, focusInPane: true, targetUsable: true), Is.False,
                "cancelled between the WM_SETFOCUS and the posted call");
            Assert.That(MenuKeyboardBorrow.HandBackRuns(Saved, Saved, borrowed: true, focusInPane: true, targetUsable: true), Is.False,
                "a new menu took a loan of its own");
            Assert.That(MenuKeyboardBorrow.HandBackRuns(Saved, Saved, borrowed: false, focusInPane: false, targetUsable: true), Is.False);
            Assert.That(MenuKeyboardBorrow.HandBackRuns(Saved, Saved, borrowed: false, focusInPane: true, targetUsable: false), Is.False);
        }

        [Test]
        public void Forget_CancelsAPendingHandBack()
        {
            // The jump-to-pane key and the search box give the pane the keyboard on purpose. A hand-back
            // already posted from that same WM_SETFOCUS must then find nothing pending (review of #321).
            var loan = new MenuKeyboardBorrow(null);
            loan.ExpectReturn(Saved);
            Assert.That(loan.PendingReturn, Is.EqualTo(Saved));

            loan.Forget();

            Assert.That(loan.PendingReturn, Is.EqualTo(IntPtr.Zero));
            Assert.That(MenuKeyboardBorrow.HandBackRuns(loan.PendingReturn, Saved, borrowed: false, focusInPane: true, targetUsable: true), Is.False);
        }

        [Test]
        public void MenuFor_FindsTheNearestMenuUpTheTree()
        {
            var menu = new ContextMenu();
            var row = new Border { ContextMenu = menu };
            var text = new TextBlock();
            row.Child = text;

            Assert.That(MenuKeyboardBorrow.MenuFor(text), Is.SameAs(menu));
            Assert.That(MenuKeyboardBorrow.MenuFor(row), Is.SameAs(menu));
        }

        [Test]
        public void MenuFor_SkipsADisabledElement_LikeWpf()
        {
            var outer = new ContextMenu();
            var inner = new ContextMenu();
            var row = new Border { ContextMenu = inner, IsEnabled = false };
            var host = new Border { ContextMenu = outer, Child = row };
            var text = new TextBlock();
            row.Child = text;

            Assert.That(host.Child, Is.SameAs(row));
            Assert.That(MenuKeyboardBorrow.MenuFor(text), Is.SameAs(outer));
        }

        [Test]
        public void MenuFor_NullWhenNothingHasAMenu()
        {
            var row = new Border { Child = new TextBlock() };
            Assert.That(MenuKeyboardBorrow.MenuFor(row.Child), Is.Null);
            Assert.That(MenuKeyboardBorrow.MenuFor(null), Is.Null);
        }

        [Test]
        public void BeforeOpen_IgnoresANullMenu()
        {
            // The pane's opening handler passes whatever MenuFor found, which is null for a spot with
            // no menu; that must not throw or borrow.
            Assert.That(() => new MenuKeyboardBorrow(null).BeforeOpen(null), Throws.Nothing);
        }
    }
}
