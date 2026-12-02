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
        public const string Version = "4.6.0";

        public static readonly Item[] Items =
        {
            new Item("Dropping onto folders is opt-in",
                "Dropping files from Explorer onto a folder in the pane now adds a pin and leaves the files where they are. Turn on Drop onto folders under Settings > Pane to move or copy them instead."),
            new Item("See what a drop will do",
                "While you drag, a blue line or outline means only the pane changes, and an amber folder with its label means files will be moved or copied."),
            new Item("New in 4.5.1",
                "Escape closes pane menus, and a Settings search result lands on a control you can use."),
        };
    }
}
