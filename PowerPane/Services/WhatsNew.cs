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
        public const string Version = "4.10.2";

        public static readonly Item[] Items =
        {
            new Item("Settings that could not be read",
                "A settings file saved with a byte-order mark now loads. One that cannot be read is kept as settings.json.unreadable, and PowerPane says so."),
            new Item("Hung Explorer windows",
                "A hung Explorer window whose content is out of place no longer freezes every pane."),
            new Item("New windows on a busy PC",
                "The pane no longer covers a new Explorer window's tabs and address bar while Explorer is still laying them out."),
        };
    }
}
