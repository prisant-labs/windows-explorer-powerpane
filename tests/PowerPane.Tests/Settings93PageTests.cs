using System.Collections.Generic;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.UI.Settings.Pages;

namespace PowerPane.Tests
{
    /// <summary>The pure decisions #93's two pages (Keyboard, Backup & restore) pull out of their
    /// UI so they are unit-testable with no window, no SettingsStore, and no GroupStore.
    /// See <see cref="KeyboardPage.ValidateHotkeyText"/> and the message formatters on
    /// <see cref="BackupPage"/>.</summary>
    [TestFixture]
    public class Settings93PageTests
    {
        // ---- KeyboardPage.ValidateHotkeyText ----------------------
        //
        // Pins the same contract as the old text box's LostFocus handler at commit 068301b
        // (SettingsPanel.xaml.cs's HotkeysBlock): HotkeyService.TryParse decides accept/revert,
        // and a trimmed value is kept only when it parses.

        [TestCase("ctrl+shift+Q")]
        [TestCase("alt+F4")]
        [TestCase("  ctrl+shift+Q  ")]
        public void ValidateHotkeyText_ValidSpec_IsAcceptedAndTrimmed(string input)
        {
            bool accepted;
            string result = KeyboardPage.ValidateHotkeyText(input, "ctrl+shift+Z", out accepted);

            Assert.That(accepted, Is.True);
            Assert.That(result, Is.EqualTo(input.Trim()));
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("garbage")]
        [TestCase("Q")]                 // a bare key with no modifier: HotkeyService.TryParse rejects this on purpose
        [TestCase("ctrl+shift")]        // modifiers but no terminating key
        public void ValidateHotkeyText_InvalidSpec_RevertsToLastValid(string input)
        {
            bool accepted;
            string result = KeyboardPage.ValidateHotkeyText(input, "ctrl+shift+Z", out accepted);

            Assert.That(accepted, Is.False);
            Assert.That(result, Is.EqualTo("ctrl+shift+Z"));
        }

        // ---- BackupPage message formatters ------------------------

        [Test]
        public void ExportMessages_NameThePathAndTheException()
        {
            Assert.That(BackupPage.ExportedMessage(@"C:\Demo\PowerPane-settings.json"), Is.EqualTo(@"Exported to C:\Demo\PowerPane-settings.json"));
            Assert.That(BackupPage.ExportFailedMessage("disk is full"), Is.EqualTo("Export failed: disk is full"));
        }

        // ---- snapshots (#402) -------------------------------------

        private static SnapshotProfile Profile(string name, string folder, int groups, int pins, bool unreadable = false, bool extra = false)
        {
            return new SnapshotProfile { Name = name, Folder = folder, Groups = groups, Pins = pins, Unreadable = unreadable, Extra = extra };
        }

        [TestCase(SnapshotInfo.Manual, null, "Snapshot")]
        [TestCase(SnapshotInfo.Manual, "Before tidying", "Before tidying")]
        [TestCase(SnapshotInfo.BeforeRestore, null, "Before a restore")]
        [TestCase(SnapshotInfo.BeforeImport, null, "Before importing a file")]
        [TestCase(SnapshotInfo.BeforeUpdate, null, "Before version 4.10.0 first ran")]
        [TestCase("from-a-later-version", null, "Snapshot")]
        public void TitleOf_UsesTheNameOrTheReason(string reason, string name, string expected)
        {
            Assert.That(BackupPage.TitleOf(new SnapshotInfo { Reason = reason, Name = name, AppVersion = "4.10.0" }), Is.EqualTo(expected));
        }

        [Test]
        public void Contents_CountsASharedFolderOnce_AndSkipsAnExtraOne()
        {
            var info = new SnapshotInfo { Profiles = new List<SnapshotProfile> { Profile("Work", "g0", 2, 5), Profile("Copy", "g0", 2, 5), Profile("Gone", "g1", 4, 9, extra: true) } };
            Assert.That(BackupPage.Contents(info), Is.EqualTo("2 profiles, 2 groups, 5 pins"));
            info.Profiles = new List<SnapshotProfile> { Profile("Work", "g0", 1, 1) };
            Assert.That(BackupPage.Contents(info), Is.EqualTo("1 profile, 1 group, 1 pin"));
        }

        [Test]
        public void UnreadableNote_NamesOnlyFoldersThatDidNotAnswer()
        {
            var info = new SnapshotInfo { Profiles = new List<SnapshotProfile> { Profile("Work", "g0", 1, 1), Profile("New", null, 0, 0) } };
            Assert.That(BackupPage.UnreadableNote(info), Is.Null);
            Assert.That(BackupPage.MissingNote(info), Is.EqualTo("New had no groups folder"));
            info.Profiles.Add(Profile("Team", null, 0, 0, unreadable: true));
            Assert.That(BackupPage.UnreadableNote(info), Is.EqualTo("The groups of Team could not be read, so they are not in it."));
            Assert.That(BackupPage.MissingNote(info), Is.EqualTo("New had no groups folder"));
        }

        [Test]
        public void RestoredNote_SaysWhatStayedAndWhichPasswordsAreMissing()
        {
            var none = new List<string>();
            Assert.That(BackupPage.RestoredNote(true, none, none, none), Is.EqualTo("Your earlier setup is in the list as \"Before a restore\"."));
            Assert.That(BackupPage.RestoredNote(false, none, none, none), Does.Contain("went to the Recycle Bin"));
            Assert.That(BackupPage.RestoredNote(false, none, new List<string> { @"C:\Demo\Groups.~old~1" }, none),
                Does.Contain(@"are still in: C:\Demo\Groups.~old~1.").And.Not.Contain("went to the Recycle Bin"));
            Assert.That(BackupPage.RestoredNote(false, new List<string> { "Team" }, none, new List<string> { "Demo server" }),
                Does.Contain("The groups of Team were not in the snapshot").And.Contain("Type the password again for: Demo server."));
        }
    }
}
