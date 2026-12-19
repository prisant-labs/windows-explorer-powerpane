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
        public const string Version = "4.8.0";

        public static readonly Item[] Items =
        {
            new Item("Mark a glitch",
                "Saw the pane misbehave? Right-click the tray icon and choose Troubleshooting, Mark a glitch. The log then has the moment and the numbers around it."),
            new Item("Steadier attaching",
                "A window Windows kept ready in the background gets time to settle before the pane attaches, and a window drag reads the tab in front."),
            new Item("Lighter on Explorer",
                "Expanding and collapsing no longer saves to disk on the thread the pane shares with Explorer."),
            new Item("New in 4.7.1",
                "A click in the pane opens the folder in the tab in front, and a dialog that refuses the pane is left alone."),
        };
    }
}
