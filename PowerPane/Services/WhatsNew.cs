namespace PowerPane.Services
{
    /// <summary>The short summary of this version on the About page (#208). It ships inside the
    /// program rather than arriving over the network, because the update check is PowerPane's only
    /// request of its own, and because this way it also works offline.
    ///
    /// Update this at every release, as docs/DEVELOPMENT.md's release steps say. A unit test fails
    /// when <see cref="Version"/> differs from the assembly's version, so a release cannot ship the
    /// last release's summary by accident. Keep it to a few lines: the full notes are one click away.</summary>
    internal static class WhatsNew
    {
        internal struct Item
        {
            public readonly string Title;
            public readonly string Summary;

            public Item(string title, string summary)
            {
                Title = title;
                Summary = summary;
            }
        }

        /// <summary>The version these lines describe, spelled as its release tag spells it after the "v".</summary>
        public const string Version = "4.10.0";

        public static readonly Item[] Items =
        {
            new Item("Snapshots",
                "Settings, Backup & restore can save your settings, groups and pins inside PowerPane, and go back to them from a list."),
            new Item("Saved for you",
                "PowerPane takes a snapshot by itself when a new version first starts and before you import a file. It keeps the newest ten of its own."),
            new Item("Export and Import",
                "The buttons for a settings file have new names. A file that is damaged or not PowerPane's no longer changes your settings."),
        };
    }
}
