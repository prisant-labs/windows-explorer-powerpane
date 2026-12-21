using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.Tests
{
    /// <summary>Covers the pure decisions behind "Double-clicking a tab or group name" (#368): the
    /// choices and their default, storing and normalizing them, what a double-click does from the
    /// group's state before the first click, and when a second press completes the first.</summary>
    [TestFixture]
    public class HeaderClicksTests
    {
        private static AppSettings Fresh()
        {
            var s = AppSettings.CreateDefault();
            s.Normalize();
            return s;
        }

        // ---- choices and storage -------------------------------------------------

        [Test]
        public void Options_ListThreeIds_DefaultFirst()
        {
            Assert.That(HeaderClicks.Options().Select(o => o.Key).ToArray(),
                Is.EqualTo(new[] { HeaderClicks.Toggle, HeaderClicks.Rename, HeaderClicks.None }));
            Assert.That(HeaderClicks.Options().Select(o => o.Value).ToArray(),
                Is.EqualTo(new[] { "Expand or collapse", "Rename", "Do nothing" }));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("sideways")]
        [TestCase("TOGGLE-ish")]
        public void Stored_IsExpandOrCollapse_ForNoValueOrAnUnknownOne(string stored)
        {
            var s = Fresh();
            s.HeaderDoubleClick = stored;
            Assert.That(HeaderClicks.Stored(s), Is.EqualTo(HeaderClicks.Toggle));
        }

        [Test]
        public void Stored_WithNoSettings_IsTheDefault()
        {
            Assert.That(HeaderClicks.Stored(null), Is.EqualTo(HeaderClicks.Toggle));
        }

        [TestCase("rename")]
        [TestCase("none")]
        public void Set_StoresANonDefaultChoice(string id)
        {
            var s = Fresh();
            HeaderClicks.Set(s, id);
            Assert.That(s.HeaderDoubleClick, Is.EqualTo(id));
            Assert.That(HeaderClicks.Stored(s), Is.EqualTo(id));
        }

        [TestCase("toggle")]
        [TestCase("nonsense")]
        [TestCase(null)]
        public void Set_TheDefaultOrAnUnknownId_StoresNoValue(string id)
        {
            var s = Fresh();
            s.HeaderDoubleClick = "rename";
            HeaderClicks.Set(s, id);
            Assert.That(s.HeaderDoubleClick, Is.Null);
        }

        [TestCase("rename", "rename")]
        [TestCase("none", "none")]
        [TestCase("toggle", null)]
        [TestCase("open-tab", null)]
        [TestCase(null, null)]
        public void Normalize_KeepsKnownChoices_AndDropsTheDefaultAndUnknownOnes(string stored, string expected)
        {
            var s = AppSettings.CreateDefault();
            s.HeaderDoubleClick = stored;
            s.Normalize();
            Assert.That(s.HeaderDoubleClick, Is.EqualTo(expected));
        }

        private static string ToJson(AppSettings s)
        {
            var ser = new DataContractJsonSerializer(typeof(AppSettings));
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, s);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static AppSettings FromJson(string json)
        {
            var ser = new DataContractJsonSerializer(typeof(AppSettings));
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (AppSettings)ser.ReadObject(ms);
        }

        [Test]
        public void DefaultSettings_WriteNoHeaderDoubleClickKey()
        {
            Assert.That(ToJson(Fresh()), Does.Not.Contain("headerDoubleClick"));
        }

        [TestCase("rename")]
        [TestCase("none")]
        public void Json_RoundTrip_KeepsAChoice(string id)
        {
            var s = Fresh();
            HeaderClicks.Set(s, id);
            var json = ToJson(s);
            Assert.That(json, Does.Contain("\"headerDoubleClick\":\"" + id + "\""));
            var back = FromJson(json);
            back.Normalize();
            Assert.That(HeaderClicks.Stored(back), Is.EqualTo(id));
        }

        [Test]
        public void OlderSettings_WithoutTheKey_LoadWithTheDefault()
        {
            var json = ToJson(Fresh());
            var back = FromJson(json);
            back.Normalize();
            Assert.That(back.HeaderDoubleClick, Is.Null);
            Assert.That(HeaderClicks.Stored(back), Is.EqualTo(HeaderClicks.Toggle));
        }

        /// <summary>A build from before this setting has no member for the key. Reading a newer file
        /// with that shape of contract skips the key, and its next save drops it, which resets the
        /// choice to the default after a downgrade.</summary>
        [DataContract(Name = "AppSettings", Namespace = "http://schemas.datacontract.org/2004/07/PowerPane.Models")]
        private sealed class OlderSettings
        {
            [DataMember(Name = "keyboardNav", Order = 1, EmitDefaultValue = false)]
            public bool KeyboardNav { get; set; }
        }

        [Test]
        public void OlderReader_SkipsTheKey_AndItsSaveDropsIt()
        {
            var s = Fresh();
            HeaderClicks.Set(s, HeaderClicks.Rename);
            var json = ToJson(s);
            var older = new DataContractJsonSerializer(typeof(OlderSettings));
            OlderSettings read;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                read = (OlderSettings)older.ReadObject(ms);
            string resaved;
            using (var ms = new MemoryStream())
            {
                older.WriteObject(ms, read);
                resaved = Encoding.UTF8.GetString(ms.ToArray());
            }
            Assert.That(resaved, Does.Not.Contain("headerDoubleClick"));
            var back = FromJson(resaved);
            Assert.That(HeaderClicks.Stored(back), Is.EqualTo(HeaderClicks.Toggle));
        }

        // ---- decisions -----------------------------------------------------------

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void Decide_Rename_RenamesWhateverTheState(bool openBefore, bool isTab)
        {
            Assert.That(HeaderClicks.Decide(HeaderClicks.Rename, openBefore, isTab), Is.EqualTo(HeaderClickOutcome.Rename));
        }

        /// <summary>The target is the opposite of the state before the first click: a collapsed group
        /// whose tab was double-clicked ends open on that tab, and an open one ends closed.</summary>
        [TestCase(true, true, "Close")]
        [TestCase(false, true, "Open")]
        [TestCase(true, false, "Close")]
        [TestCase(false, false, "Open")]
        public void Decide_Toggle_TargetsTheOppositeOfTheStateBeforeTheFirstClick(bool openBefore, bool isTab, string expected)
        {
            Assert.That(HeaderClicks.Decide(HeaderClicks.Toggle, openBefore, isTab).ToString(), Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("unknown")]
        public void Decide_NoChoiceOrAnUnknownOne_IsExpandOrCollapse(string choice)
        {
            Assert.That(HeaderClicks.Decide(choice, true, true), Is.EqualTo(HeaderClickOutcome.Close));
            Assert.That(HeaderClicks.Decide(choice, false, false), Is.EqualTo(HeaderClickOutcome.Open));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Decide_DoNothing_OnATab_DoesNothingMoreThanTheFirstClick(bool openBefore)
        {
            Assert.That(HeaderClicks.Decide(HeaderClicks.None, openBefore, true), Is.EqualTo(HeaderClickOutcome.Nothing));
        }

        /// <summary>The second press stopped the header's single-click timer, so with Do nothing the
        /// pair still toggles once, as one click does.</summary>
        [TestCase(true, "Close")]
        [TestCase(false, "Open")]
        public void Decide_DoNothing_OnAHeader_TogglesOnceAsOneClickWould(bool openBefore, string expected)
        {
            Assert.That(HeaderClicks.Decide(HeaderClicks.None, openBefore, false).ToString(), Is.EqualTo(expected));
        }

        /// <summary>A slow pair lets the header's timer toggle the group before the second press; the
        /// absolute target then matches the state already reached, so nothing flips a second time.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Decide_Toggle_EndsTheSame_WhetherTheTimerFiredOrNot(bool openBefore)
        {
            var outcome = HeaderClicks.Decide(HeaderClicks.Toggle, openBefore, false);
            bool target = outcome == HeaderClickOutcome.Open;
            bool afterUnfiredTimer = openBefore;   // fast pair: the timer was stopped
            bool afterFiredTimer = !openBefore;    // slow pair: the timer toggled once already
            Assert.That(target, Is.Not.EqualTo(afterUnfiredTimer));
            Assert.That(target, Is.EqualTo(afterFiredTimer));
        }

        [Test]
        public void MenuText_FollowsTheGroupsState()
        {
            Assert.That(HeaderClicks.MenuText(true), Is.EqualTo("Collapse group"));
            Assert.That(HeaderClicks.MenuText(false), Is.EqualTo("Expand group"));
        }

        // ---- the pending press ---------------------------------------------------

        private const string Root = @"C:\Demo\Groups";
        private const string Group = @"C:\Demo\Groups\01_Projects";

        private static string Tab(string folder) { return HeaderClicks.TargetKey(true, Root, Group, Group + "\\" + folder); }

        [Test]
        public void Pending_SecondPressOnTheSameTab_WithinTheTime_Matches_AndCarriesTheEarlierState()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, false);
            bool openBefore;
            Assert.That(p.TryMatch(Tab("01_Apollo"), 1300, 500, out openBefore), Is.True);
            Assert.That(openBefore, Is.False);
        }

        [Test]
        public void Pending_AnAdjacentTab_DoesNotMatch()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, true);
            bool openBefore;
            Assert.That(p.TryMatch(Tab("02_Borealis"), 1100, 500, out openBefore), Is.False);
        }

        [Test]
        public void Pending_TheSameTabInAnotherProfile_DoesNotMatch()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, true);
            bool openBefore;
            var other = HeaderClicks.TargetKey(true, @"C:\Demo\Other", Group, Group + "\\01_Apollo");
            Assert.That(p.TryMatch(other, 1100, 500, out openBefore), Is.False);
        }

        [Test]
        public void Pending_ATabAndItsGroupsHeader_NeverShareAKey()
        {
            Assert.That(HeaderClicks.TargetKey(true, Root, Group, null),
                Is.Not.EqualTo(HeaderClicks.TargetKey(false, Root, Group, null)));
        }

        [Test]
        public void Pending_PastTheDoubleClickTime_DoesNotMatch()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, true);
            bool openBefore;
            Assert.That(p.TryMatch(Tab("01_Apollo"), 1501, 500, out openBefore), Is.False);
        }

        [Test]
        public void Pending_AfterADrag_DoesNotMatch()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, true);
            p.Clear();
            bool openBefore;
            Assert.That(p.TryMatch(Tab("01_Apollo"), 1100, 500, out openBefore), Is.False);
        }

        [Test]
        public void Pending_IsUsedUp_SoAThirdPressStartsOver()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), 1000, true);
            bool openBefore;
            Assert.That(p.TryMatch(Tab("01_Apollo"), 1100, 500, out openBefore), Is.True);
            Assert.That(p.TryMatch(Tab("01_Apollo"), 1200, 500, out openBefore), Is.False);
        }

        [Test]
        public void Pending_SurvivesTheTickCountWrapping()
        {
            var p = new PendingHeaderPress();
            p.First(Tab("01_Apollo"), int.MaxValue - 50, true);
            bool openBefore;
            Assert.That(p.TryMatch(Tab("01_Apollo"), unchecked(int.MaxValue + 100), 500, out openBefore), Is.True);
        }

        // ---- the renamed group's folder ------------------------------------------

        [Test]
        public void RenamedGroupPath_KeepsTheOrderPrefix_AndSanitizes()
        {
            var g = new PinnedGroup { FolderPath = @"C:\Demo\Groups\03_Clients", Order = 3 };
            Assert.That(GroupStore.RenamedGroupPath(g, "Clients 2"), Is.EqualTo(@"C:\Demo\Groups\03_Clients 2"));
            Assert.That(GroupStore.RenamedGroupPath(g, "   "), Is.Null);
            Assert.That(GroupStore.RenamedGroupPath(null, "x"), Is.Null);
        }
    }
}
