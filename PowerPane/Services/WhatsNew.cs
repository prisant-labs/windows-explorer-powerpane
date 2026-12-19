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
        public const string Version = "4.7.1";

        public static readonly Item[] Items =
        {
            new Item("The front tab, every time",
                "With several tabs open in one Explorer window, a click in the pane opens the folder in the tab in front."),
            new Item("Dialogs that refuse the pane",
                "A file dialog that will not take the pane, such as one from a program run as administrator, no longer jumps about while open."),
            new Item("New in 4.7.0",
                "Right-click a tab to move or copy it to another profile, and Settings names each group by its tabs."),
        };
    }
}
