using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows.Controls;
using NUnit.Framework;
using PowerPane.Models;
using PowerPane.Services;
using PowerPane.UI;

namespace PowerPane.Tests
{
    /// <summary>The tab menu's "Move to profile" and "Copy to profile" submenus (#341): which
    /// profiles are listed, how their names are shown, and which folder a choice sends. Builds menu
    /// items only, no window.</summary>
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class ProfileSubmenuTests
    {
        private sealed class Settings3 : System.IDisposable
        {
            public readonly TempDir Temp = new TempDir();
            public readonly SettingsStore Settings;

            public Settings3(params Profile[] profiles)
            {
                var config = AppSettings.CreateDefault();
                config.Profiles = profiles.ToList();
                config.GroupsPath = profiles[0].GroupsPath;
                config.ActiveProfileIndex = 0;
                using (var fs = File.Create(Path.Combine(Temp.Path, "settings.json")))
                    new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, config);
                Settings = new SettingsStore(Temp.Path);
                Settings.Load();
            }

            public void Dispose() { Temp.Dispose(); }
        }

        private static MenuItem[] Entries(MenuItem item) { return item.Items.OfType<MenuItem>().ToArray(); }

        private static void Click(MenuItem mi)
        {
            mi.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent, mi));
        }

        [Test]
        public void ListsTheOtherProfiles_AndAChoiceSendsThatProfilesFolder()
        {
            using (var s = new Settings3(
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Home", GroupsPath = @"C:\Demo\Home" },
                new Profile { Name = "Side_projects", GroupsPath = @"C:\Demo\Side" }))
            {
                var sent = new List<string>();
                var item = new MenuItem { Header = "Move to profile" };
                GroupSection.FillProfileSubmenu(item, s.Settings, sent.Add);

                var entries = Entries(item);
                Assert.That(entries.Select(e => (string)e.Header), Is.EqualTo(new[] { "Home", "Side__projects" }),
                    "an underscore is doubled, so it shows instead of marking an access key");
                Assert.That(entries.All(e => e.IsEnabled), Is.True);

                Click(entries[1]);
                Assert.That(sent, Is.EqualTo(new[] { @"C:\Demo\Side" }));
            }
        }

        [Test]
        public void WithNoOtherProfile_ShowsOneGreyedEntry()
        {
            using (var s = new Settings3(
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Work again", GroupsPath = @"C:\Demo\Work" }))
            {
                var item = new MenuItem { Header = "Copy to profile" };
                GroupSection.FillProfileSubmenu(item, s.Settings, p => Assert.Fail("nothing should be sent"));

                var entries = Entries(item);
                Assert.That(entries.Select(e => (string)e.Header), Is.EqualTo(new[] { "No other profile" }));
                Assert.That(entries[0].IsEnabled, Is.False);
            }
        }

        [Test]
        public void FillingAgain_ReplacesTheList()
        {
            // The menu fills its lists again each time it opens, so a profile added since shows up.
            using (var s = new Settings3(
                new Profile { Name = "Work", GroupsPath = @"C:\Demo\Work" },
                new Profile { Name = "Home", GroupsPath = @"C:\Demo\Home" }))
            {
                var item = new MenuItem();
                GroupSection.FillProfileSubmenu(item, s.Settings, p => { });
                s.Settings.Current.Profiles.Add(new Profile { Name = "Travel", GroupsPath = @"C:\Demo\Travel" });
                GroupSection.FillProfileSubmenu(item, s.Settings, p => { });

                Assert.That(Entries(item).Select(e => (string)e.Header), Is.EqualTo(new[] { "Home", "Travel" }));
            }
        }
    }
}
