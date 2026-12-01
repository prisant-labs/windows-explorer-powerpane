using System.IO;
using System.Runtime.Serialization.Json;
using System.Windows;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;
using PowerPane.UI;

namespace PowerPane.Tests
{
    /// <summary>
    /// What a file drag from Explorer does over a folder row (#328), and what the pane says it will do
    /// (#329). The folders are invented, and only the older-settings test touches the disk, in its own
    /// temporary folder.
    /// </summary>
    [TestFixture]
    public class DropIntentTests
    {
        private const string Reports = @"C:\Demo\Projects\Reports";

        // ---- zones ----

        [TestCase(0.0, (int)RowDropZone.Before)]
        [TestCase(5.9, (int)RowDropZone.Before)]
        [TestCase(6.0, (int)RowDropZone.Into)]
        [TestCase(12.0, (int)RowDropZone.Into)]
        [TestCase(18.0, (int)RowDropZone.Into)]
        [TestCase(18.1, (int)RowDropZone.After)]
        [TestCase(24.0, (int)RowDropZone.After)]
        public void RowZone_ASplitRowPassesItsTopAndBottomQuarters(double y, int expected)
        {
            Assert.That(DropIntent.RowZone(y, 24, splitRow: true), Is.EqualTo((RowDropZone)expected));
        }

        [TestCase(0.0)]
        [TestCase(12.0)]
        [TestCase(24.0)]
        public void RowZone_ARowThatIsNotSplitIsIntoAllOver(double y)
        {
            Assert.That(DropIntent.RowZone(y, 24, splitRow: false), Is.EqualTo(RowDropZone.Into));
        }

        [Test]
        public void RowZone_ARowWithNoHeightYetIsInto()
        {
            Assert.That(DropIntent.RowZone(0, 0, splitRow: true), Is.EqualTo(RowDropZone.Into));
        }

        // ---- actions ----

        [TestCase((int)RowDropZone.Before)]
        [TestCase((int)RowDropZone.Into)]
        [TestCase((int)RowDropZone.After)]
        public void RowAction_OffInsideAGroup_AlwaysLeavesTheDropToTheGroupsLine(int zone)
        {
            Assert.That(DropIntent.RowAction(false, inGroup: true, zone: (RowDropZone)zone), Is.EqualTo(RowDropAction.PassThrough));
        }

        [TestCase((int)RowDropZone.Before)]
        [TestCase((int)RowDropZone.Into)]
        [TestCase((int)RowDropZone.After)]
        public void RowAction_OffOutsideAGroup_RefusesTheDrop(int zone)
        {
            Assert.That(DropIntent.RowAction(false, inGroup: false, zone: (RowDropZone)zone), Is.EqualTo(RowDropAction.Refuse));
        }

        [Test]
        public void RowAction_On_TheMiddleTakesTheDropAndTheEdgesPassItOn()
        {
            Assert.That(DropIntent.RowAction(true, true, RowDropZone.Into), Is.EqualTo(RowDropAction.Into));
            Assert.That(DropIntent.RowAction(true, true, RowDropZone.Before), Is.EqualTo(RowDropAction.PassThrough));
            Assert.That(DropIntent.RowAction(true, true, RowDropZone.After), Is.EqualTo(RowDropAction.PassThrough));
            Assert.That(DropIntent.RowAction(true, false, RowDropZone.Into), Is.EqualTo(RowDropAction.Into));
        }

        // ---- labels ----

        [Test]
        public void IntoLabel_WhenThePaneWillAsk_NamesBothChoices()
        {
            Assert.That(DropIntent.IntoLabel(true, DragDropEffects.Move, Reports), Is.EqualTo("Move or copy into Reports\u2026"));
            Assert.That(DropIntent.IntoLabel(true, DragDropEffects.Link, Reports), Is.EqualTo("Move or copy into Reports\u2026"));
        }

        [TestCase(DragDropEffects.Move, "Move into Reports")]
        [TestCase(DragDropEffects.Copy, "Copy into Reports")]
        [TestCase(DragDropEffects.Link, "Create shortcut in Reports")]
        public void IntoLabel_WhenThePaneActsAtOnce_SaysWhatWillHappen(DragDropEffects effect, string expected)
        {
            Assert.That(DropIntent.IntoLabel(false, effect, Reports), Is.EqualTo(expected));
        }

        [Test]
        public void IntoLabel_ADriveRootUsesItsWholePath()
        {
            Assert.That(DropIntent.IntoLabel(false, DragDropEffects.Copy, @"D:\"), Is.EqualTo(@"Copy into D:\"));
        }

        [Test]
        public void FolderLeaf_IgnoresATrailingSeparator()
        {
            Assert.That(DropIntent.FolderLeaf(Reports + @"\"), Is.EqualTo("Reports"));
            Assert.That(DropIntent.FolderLeaf(null), Is.EqualTo(string.Empty));
        }

        [Test]
        public void AddLabel_NamesTheGroup()
        {
            Assert.That(DropIntent.AddLabel("Work"), Is.EqualTo("Add to Work"));
            Assert.That(DropIntent.AddLabel("  "), Is.EqualTo("Add to this group"));
        }

        [Test]
        public void MenuDefault_PrefersMoveThenCopyThenShortcut()
        {
            Assert.That(DropIntent.MenuDefault(DragDropEffects.Move), Is.EqualTo(DragDropEffects.Move));
            Assert.That(DropIntent.MenuDefault(DragDropEffects.Copy | DragDropEffects.Link), Is.EqualTo(DragDropEffects.Copy));
            Assert.That(DropIntent.MenuDefault(DragDropEffects.Link), Is.EqualTo(DragDropEffects.Link));
            Assert.That(DropIntent.MenuDefault(DragDropEffects.None), Is.EqualTo(DragDropEffects.None));
        }

        // ---- settings ----

        [Test]
        public void Settings_ByDefaultADropOnlyPinsAndWouldAskFirst_AndNeitherKeyIsWritten()
        {
            var s = AppSettings.CreateDefault();
            Assert.That(s.DropIntoFolders, Is.False);
            Assert.That(s.DropIntoFoldersNoAsk, Is.False, "false means the pane asks");
            var ser = new DataContractJsonSerializer(typeof(AppSettings));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, s);
                var json = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                Assert.That(json, Does.Not.Contain("\"dropIntoFolders\""));
                Assert.That(json, Does.Not.Contain("\"dropIntoFoldersNoAsk\""));
            }
        }

        [Test]
        public void Settings_BothSwitchesSurviveARoundTrip()
        {
            var s = AppSettings.CreateDefault();
            s.DropIntoFolders = true;
            s.DropIntoFoldersNoAsk = true;
            var ser = new DataContractJsonSerializer(typeof(AppSettings));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, s);
                ms.Position = 0;
                var back = (AppSettings)ser.ReadObject(ms);
                Assert.That(back.DropIntoFolders, Is.True);
                Assert.That(back.DropIntoFoldersNoAsk, Is.True);
            }
        }

        [Test]
        public void Settings_AnOlderFileLoadsWithDropsOntoFoldersOffAndAskingOn()
        {
            using (var temp = new TempDir())
            {
                File.WriteAllText(Path.Combine(temp.Path, "settings.json"),
                    "{\"groupsPath\":\"C:\\\\Demo\\\\Groups\",\"profiles\":[{\"name\":\"Work\",\"groupsPath\":\"C:\\\\Demo\\\\Groups\"}]}");
                var store = new SettingsStore(temp.Path);
                store.Load();
                Assert.That(store.Current.DropIntoFolders, Is.False);
                Assert.That(store.Current.DropIntoFoldersNoAsk, Is.False);
            }
        }
    }
}
