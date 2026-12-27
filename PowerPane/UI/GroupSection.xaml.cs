using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WinForms = System.Windows.Forms;
using PowerPane.Interop;
using PowerPane.Models;
using PowerPane.Services;

namespace PowerPane.UI
{
    /// <summary>The Groups section. Each group holds one or more tabs; a single-tab group looks like a
    /// plain group, several tabs show a scrollable tab row. Pins, tabs, and groups all drag to reorder,
    /// dragging a group onto another merges its tabs in, and dragging a tab to empty space makes it a
    /// group. Naming uses a top-level prompt because the embedded pane cannot host an inline text box.</summary>
    public partial class GroupSection : UserControl
    {
        private const string PinFormat = "PowerPanePin";
        private const string GroupFormat = "PowerPaneGroup";
        private const string TabFormat = "PowerPaneTab";

        private Action<string> _navigate;
        private Point _dragStart;
        private bool _maybeDrag;
        // Every pin, group header and tab shares these fields, so the press has to be tied to the element
        // it landed on; otherwise the drag is claimed by whichever one the pointer has reached by the time
        // it passes the threshold, and the row that moves is not the row that was grabbed.
        private object _pressedSource;
        private readonly Dictionary<FrameworkElement, DropLineAdorner> _adorners = new Dictionary<FrameworkElement, DropLineAdorner>();
        private DragGhostAdorner _ghost;
        private AdornerLayer _ghostLayer;
        private Vector _grab;

        public GroupSection()
        {
            InitializeComponent();
            // Empty space in the section is a drop target: a tab dropped here becomes its own group,
            // and files/folders dropped here are pinned to the last group.
            Root.Background = Brushes.Transparent;
            Root.AllowDrop = true;
            Root.DragOver += OnRootDragOver;
            Root.Drop += OnRootDrop;
            // Every file-drag hint is hidden on the way down, before any handler below runs, so the
            // one handler that takes the event draws the only hint on screen (#329): a line, a row,
            // or a group outline, never two at once.
            Root.PreviewDragOver += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) HideFileDropHints(false); };
            Root.DragLeave += (s, e) => HideFileDropHints(true);
            // A drop raises no DragLeave, so a group outline would outlive it without this.
            Root.PreviewDrop += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) HideFileDropHints(true); };
            Unloaded += (s, e) => Unwire();
        }

        // ---- file-drag hints (#329) ----
        private readonly Dictionary<string, FrameworkElement> _groupBlocks = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        private DropOutlineAdorner _outline;
        private AdornerLayer _outlineLayer;
        private FrameworkElement _outlined;

        /// <summary>Hide every hint a file drag from Explorer can show in this section. The row hint
        /// goes only when the drag leaves or ends: in PreviewDragOver the row's own handler, which runs
        /// next, decides whether it stays.</summary>
        private void HideFileDropHints(bool rowToo)
        {
            foreach (var a in _adorners.Values) a.Hide();
            if (_outline != null) _outline.Hide();
            if (rowToo) FolderTreeNode.ClearDropHighlight();
        }

        /// <summary>Outline a whole group in blue with an "Add to" label: a drop here adds a pin to it.</summary>
        private void ShowGroupOutline(PinnedGroup group)
        {
            if (group == null) return;
            FrameworkElement block;
            if (!_groupBlocks.TryGetValue(group.FolderPath ?? string.Empty, out block) || block == null) return;
            if (!ReferenceEquals(block, _outlined))
            {
                if (_outline != null && _outlineLayer != null)
                {
                    try { _outlineLayer.Remove(_outline); } catch (InvalidOperationException) { }
                }
                _outline = null; _outlineLayer = null; _outlined = null;
                var layer = AdornerLayer.GetAdornerLayer(block);
                if (layer == null) return;
                _outline = new DropOutlineAdorner(block);
                layer.Add(_outline);
                _outlineLayer = layer;
                _outlined = block;
            }
            FolderTreeNode.ClearDropHighlight();
            _outline.Show(DropIntent.AddLabel(PinTargetName(group)));
        }

        /// <summary>The name a drop hint gives for where a pin will go: the tab it lands in. A group
        /// with several tabs pins into its active tab, so its combined "Projects / Clients" name would
        /// say less than the truth.</summary>
        private static string PinTargetName(PinnedGroup group)
        {
            var tab = group != null ? group.Active : null;
            return tab != null && !string.IsNullOrWhiteSpace(tab.Name) ? tab.Name : GroupStore.DisplayName(group);
        }

        // The section listens for its own data so a groups change repaints just this section, and
        // probe/icon results arriving from the worker repaint it with the corrected state.
        private bool _sectionWired;
        private bool _rebuildQueued;
        private bool _detached;

        private void Wire()
        {
            if (_sectionWired || _detached) return;
            _sectionWired = true;
            if (App.Groups != null) App.Groups.GroupsChanged += QueueRebuild;
            PathStatus.Changed += QueueRebuild;
        }

        private void Unwire()
        {
            if (!_sectionWired) return;
            _sectionWired = false;
            if (App.Groups != null) App.Groups.GroupsChanged -= QueueRebuild;
            PathStatus.Changed -= QueueRebuild;
        }

        /// <summary>Release this section's subscriptions for good. Called by the pane, because a pane
        /// hosted in an HwndSource never raises Unloaded. It is final: a rebuild queued before the pane
        /// closed used to run afterwards and subscribe the section to the static events again, which
        /// kept it in memory and rebuilding for the life of the process
        /// (prisant-labs/windows-explorer-powerpane#69).</summary>
        public void Detach() { _detached = true; Unwire(); StopHeaderTimers(); }

        private void QueueRebuild()
        {
            if (_rebuildQueued || _detached) return;
            _rebuildQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _rebuildQueued = false;
                if (_navigate != null && !_detached) Build(_navigate);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void OnRootDragOver(object sender, DragEventArgs e)
        {
            UpdateGhost(e);
            if (e.Data.GetDataPresent(TabFormat)) e.Effects = DragDropEffects.Move;
            // The Link cursor tells the truth here: dropping on empty space creates a shortcut pin.
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Link;
                // The pin goes to the last group, so that is the group the hint outlines (#329).
                var groups = App.Groups != null ? App.Groups.ShownGroups : null;
                if (groups != null && groups.Count > 0) ShowGroupOutline(groups[groups.Count - 1]);
                else FolderTreeNode.ClearDropHighlight();
            }
            else e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void OnRootDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(TabFormat))
            {
                e.Handled = true;
                var tr = e.Data.GetData(TabFormat) as TabRef;
                if (tr == null) return;
                var src = FindTab(tr.TabFolder);
                if (src.Item2 != null)
                {
                    var srcGroup = src.Item1; var srcTab = src.Item2;
                    App.Groups.PostEdit(store => store.MoveTabToNewGroup(srcGroup, srcTab));
                }
                return;
            }
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Handled = true;
                FolderTreeNode.ClearDropHighlight();
                PinToLastGroup(e.Data.GetData(DataFormats.FileDrop) as string[]);
            }
        }

        // Pin dropped paths to the last group's active tab; with no groups yet, create one.
        private static void PinToLastGroup(string[] paths)
        {
            if (paths == null || paths.Length == 0 || App.Groups == null) return;
            // Through PostEdit, so a profile switch before this runs cannot create "Pinned" in the
            // new profile's folder: CreateGroup takes no group for a stale check to catch (#75).
            App.Groups.PostEdit(store =>
            {
                try
                {
                    var groups = store.ShownGroups;
                    var last = groups.Count > 0 ? groups[groups.Count - 1] : store.CreateGroup("Pinned");
                    if (last == null) return;
                    store.AddPins(last.Active, paths.Where(PathIsReal).ToList());
                }
                catch (Exception ex) { Log.Error("pin to last group", ex); }
            });
        }

        // Pin dropped paths (files or folders) to a specific group. Runs on the worker because it
        // verifies the paths and writes .lnk files.
        private static void PinPaths(PinnedGroup group, string[] paths)
        {
            if (group == null || paths == null || paths.Length == 0 || App.Groups == null) return;
            App.Groups.PostEdit(store =>
            {
                try { store.AddPins(group.Active, paths.Where(PathIsReal).ToList()); }
                catch (Exception ex) { Log.Error("pin paths", ex); }
            });
        }

        private static bool PathIsReal(string path)
        {
            try { return !string.IsNullOrEmpty(path) && (System.IO.Directory.Exists(path) || System.IO.File.Exists(path)); }
            catch { return false; }
        }

        public void Build(Action<string> navigate)
        {
            if (_detached) return;
            _navigate = navigate;
            Wire();
            StopHeaderTimers();
            RememberTabOffsets();
            _groupParts.Clear();
            // A header from the last build and its menus stayed in this map for the life of the
            // section, because nothing ever cleared it (#369).
            _chevrons.Clear();
            Root.Children.Clear();
            _adorners.Clear();
            // The layer drops an adorner whose element left the tree; only the references go here.
            _groupBlocks.Clear();
            _outline = null; _outlineLayer = null; _outlined = null;
            if (App.Groups == null) return;

            // A group whose tabs are all hidden is not drawn; Settings still lists it (#420).
            var groups = App.Groups.ShownGroups;
            long traced = PerfTrace.GroupBuildBegin(groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                AddGroup(groups[i]);
                if (i < groups.Count - 1) Root.Children.Add(UiHelpers.MakeSeparator());
            }
            if (groups.Count == 0) Root.Children.Add(BuildAddGroupRow());
            PerfTrace.GroupBuildEnd(groups.Count, traced);
        }

        private void Rebuild() { Build(_navigate); }

        private void AddGroup(PinnedGroup group)
        {
            group.Expanded = UiState.GetExpanded("group:" + group.FolderPath, group.Expanded);
            var items = new StackPanel();
            RotateTransform chevron;
            FrameworkElement header = group.VisibleTabs.Count > 1
                ? BuildTabRow(group, items, out chevron)
                : BuildSingleHeader(group, items, out chevron);

            // active tab pins (folders and files alike; files open, folders navigate)
            var active = group.Active;
            if (active != null)
            {
                var capturedGroup = group;
                var pinCtx = new PinDropContext
                {
                    GroupName = PinTargetName(group), // the tab the pin lands in, as the drag hints say (#329)
                    PinHere = paths => PinPaths(capturedGroup, paths)
                };
                foreach (var pin in active.Items)
                {
                    var captured = pin;
                    // The last scan fixed Exists; a probe since then may disagree (#136).
                    GroupStore.RefreshLiveness(captured);
                    var node = new FolderTreeNode(pin.DisplayName, pin.TargetPath, pin.Exists, _navigate, 0,
                        captured.IsFile, null, pinCtx, pinnedToTop: captured.PinnedToTop);
                    LazyContextMenu.Attach(node.Row, () => BuildPinMenu(group, active, captured, node.Row));
                    WirePinDragSource(node.Row, captured);
                    items.Children.Add(node);
                }
            }
            EnableItemsDrop(items, group);

            if (!group.Expanded) { items.Visibility = Visibility.Collapsed; items.MaxHeight = 0; }
            else chevron.Angle = 90;
            _groupParts[group.FolderPath ?? string.Empty] = new GroupParts { Group = group, Items = items, Chevron = chevron };

            // Header and rows go in together, so a group with nothing left after filtering goes away
            // instead of leaving its name over an empty gap.
            var block = new StackPanel { Tag = UiHelpers.FilterBlockTag };
            block.Children.Add(header);
            block.Children.Add(items);
            Root.Children.Add(block);
            _groupBlocks[group.FolderPath ?? string.Empty] = block; // what a file drag outlines (#329)
        }

        // ---- single-tab header ----
        private FrameworkElement BuildSingleHeader(PinnedGroup group, StackPanel items, out RotateTransform chevron)
        {
            var tab = group.Active; // the only one that shows, though others may be hidden (#420)
            TextBlock label;
            Grid header = null;
            string key = HeaderClicks.TargetKey(false, GroupsRoot(), group.FolderPath, null);
            int pressedAt = 0;
            Func<DependencyObject, bool> onPlus = src => UiHelpers.IsInsideButton(src, header);
            var hooks = new HeaderClickHooks
            {
                IgnorePress = onPlus,
                TimerCreated = t => _headerTimers.Add(t),
                ConsumeRelease = true,
                // The first press remembers the group's state, because a slow pair lets the header's
                // timer toggle it before the second press arrives (#368).
                Pressed = e =>
                {
                    pressedAt = e.Timestamp;
                    if (e.ClickCount == 1) _namePress.First(key, e.Timestamp, group.Expanded);
                }
            };
            header = UiHelpers.BuildHeader(tab.Name,
                () => { group.Expanded = !group.Expanded; UiState.SetExpanded("group:" + group.FolderPath, group.Expanded); UiHelpers.ToggleExpand(items, ChevronOf(header), group.Expanded); },
                () =>
                {
                    bool openBefore;
                    if (!_namePress.TryMatch(key, pressedAt, WinForms.SystemInformation.DoubleClickTime, out openBefore))
                        openBefore = group.Expanded;
                    RunNameDoubleClick(group, tab, header, openBefore, false);
                },
                out chevron, out label, hooks);
            var headerIcon = BuildTabIcon(tab, label.Foreground, 11);
            if (headerIcon != null) UiHelpers.AddLeadingIcon(header, label, headerIcon);
            header.ContextMenu = BuildGroupMenu(group, tab, header);
            AddPlusButton(header, group);
            WireGroupDrag(header, group, onPlus);
            EnableGroupDrop(header, group);
            _chevrons[header] = chevron;
            return header;
        }

        private readonly Dictionary<FrameworkElement, RotateTransform> _chevrons = new Dictionary<FrameworkElement, RotateTransform>();
        private RotateTransform ChevronOf(FrameworkElement header) { RotateTransform r; return _chevrons.TryGetValue(header, out r) ? r : null; }

        // ---- double-click on a tab or a group's name (#368) ----
        // The first click on a tab rebuilds the section, so the press, the group's parts and the tab
        // strip's scroll offset are kept here, on the section, rather than on the controls a build
        // throws away.
        private readonly PendingHeaderPress _namePress = new PendingHeaderPress();
        private readonly List<System.Windows.Threading.DispatcherTimer> _headerTimers = new List<System.Windows.Threading.DispatcherTimer>();
        private readonly Dictionary<string, GroupParts> _groupParts = new Dictionary<string, GroupParts>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScrollViewer> _tabScrollers = new Dictionary<string, ScrollViewer>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, double> _tabOffsets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        // The release that follows a handled tab double-click. Left alone it would select the tab and
        // open the group again, undoing a collapse.
        private bool _swallowTabRelease;
        // A second press that WPF counts as a double-click but that landed on another tab than the
        // first: it is a first press of its own, selects on release, and never starts a drag.
        private object _tabClickOnly;

        private sealed class GroupParts
        {
            public PinnedGroup Group;
            public StackPanel Items;
            public RotateTransform Chevron;
        }

        private string GroupsRoot() { return App.Groups != null ? App.Groups.Root : null; }

        private void StopHeaderTimers()
        {
            foreach (var t in _headerTimers) t.Stop();
            _headerTimers.Clear();
        }

        /// <summary>Keeps each tab strip's scroll offset across a rebuild, so the tab under the pointer
        /// for the second press of a double-click is the tab under it for the first (#368). A strip
        /// that has not been laid out yet keeps the offset it was given.</summary>
        private void RememberTabOffsets()
        {
            var next = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _tabScrollers)
            {
                double prior;
                _tabOffsets.TryGetValue(kv.Key, out prior);
                next[kv.Key] = kv.Value.ActualWidth > 0 ? kv.Value.HorizontalOffset : prior;
            }
            _tabOffsets = next;
            _tabScrollers.Clear();
        }

        private bool GroupOpen(string folder, PinnedGroup fallback)
        {
            GroupParts p;
            return folder != null && _groupParts.TryGetValue(folder, out p) ? p.Group.Expanded : fallback.Expanded;
        }

        /// <summary>Opens or closes a group as its chevron would, read from the parts the current
        /// build made for it, so a menu or a press from a replaced control still reaches the group on
        /// screen. The saved state is written on its own lane (#359).</summary>
        private void SetGroupOpen(string folder, bool open)
        {
            GroupParts p;
            if (folder == null || !_groupParts.TryGetValue(folder, out p)) return;
            if (p.Group.Expanded == open) return;
            p.Group.Expanded = open;
            UiState.SetExpanded("group:" + p.Group.FolderPath, open);
            UiHelpers.ToggleExpand(p.Items, p.Chevron, open);
        }

        private void RunNameDoubleClick(PinnedGroup group, PinnedTab tab, FrameworkElement owner, bool openBefore, bool isTab)
        {
            var choice = HeaderClicks.Stored(App.Settings != null ? App.Settings.Current : null);
            switch (HeaderClicks.Decide(choice, openBefore, isTab))
            {
                case HeaderClickOutcome.Rename:
                    if (isTab) RenameTab(group, tab, owner);
                    else RenameGroupOrTab(group, tab, owner);
                    break;
                case HeaderClickOutcome.Open: SetGroupOpen(group.FolderPath, true); break;
                case HeaderClickOutcome.Close: SetGroupOpen(group.FolderPath, false); break;
            }
        }

        /// <summary>"Expand group" or "Collapse group", worded when the menu opens and read again when
        /// it is chosen, because a chevron click since the menu was built may have changed the state.</summary>
        private MenuItem BuildExpandItem(PinnedGroup group, ContextMenu menu)
        {
            string folder = group.FolderPath;
            var item = Item(HeaderClicks.MenuText(group.Expanded), () => SetGroupOpen(folder, !GroupOpen(folder, group)));
            menu.Opened += (s, e) => item.Header = HeaderClicks.MenuText(GroupOpen(folder, group));
            return item;
        }

        // ---- multi-tab row ----
        private FrameworkElement BuildTabRow(PinnedGroup group, StackPanel items, out RotateTransform chevron)
        {
            var grid = new Grid { Margin = new Thickness(6, 6, 8, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            chevron = new RotateTransform(0);
            var glyph = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = UiHelpers.IconFont(),
                FontSize = 10,
                Foreground = UiHelpers.AppBrush("ChevronColor"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = chevron
            };
            var rt = chevron;
            var chevHit = new Border { Width = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = glyph };
            // The first release toggles at once; the second press and release of a double-click are
            // used up, so the group no longer closes and opens again (#368).
            bool skipChevronRelease = false;
            chevHit.PreviewMouseLeftButtonDown += (s, e) => skipChevronRelease = e.ClickCount >= 2;
            chevHit.MouseLeftButtonUp += (s, e) =>
            {
                if (skipChevronRelease) { skipChevronRelease = false; e.Handled = true; return; }
                group.Expanded = !group.Expanded; UiState.SetExpanded("group:" + group.FolderPath, group.Expanded); UiHelpers.ToggleExpand(items, rt, group.Expanded);
            };
            WireGroupDrag(chevHit, group); // drag the chevron to move the whole tab group
            Grid.SetColumn(chevHit, 0);
            grid.Children.Add(chevHit);

            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            // The index is the tab's place in Tabs, which SetActiveTab takes, so hidden tabs count (#420).
            for (int i = 0; i < group.Tabs.Count; i++)
                if (!group.Tabs[i].Hidden) bar.Children.Add(BuildTabButton(group, group.Tabs[i], i));

            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = bar,
                Tag = "tabscroll" // SidebarControl's wheel handler routes horizontal scroll here
            };
            // A click on a tab rebuilds the section, which used to put the strip back at its start, so
            // the second press of a double-click could land on another tab (#368). ScrollViewer
            // queues the offset until it is laid out.
            double offset;
            if (group.FolderPath != null && _tabOffsets.TryGetValue(group.FolderPath, out offset) && offset > 0)
                scroller.ScrollToHorizontalOffset(offset);
            if (group.FolderPath != null) _tabScrollers[group.FolderPath] = scroller;
            scroller.AllowDrop = true;
            scroller.DragOver += (s, e) => OnTabBarDragOver(bar, group, e);
            // WPF raises DragLeave each time the pointer crosses from one tab to the next inside the
            // row, and when the placeholder appears under it, so the placeholder blinked out between
            // DragOvers (#333). Only a pointer that has really left the row takes it away. The cursor
            // is read from Windows: DragLeave's own position is measured from the wrong element (WPF
            // passes the new target's point with the old target, and (0,0) when the drag leaves the
            // window), so it can read as inside the row after the pointer has left.
            scroller.DragLeave += (s, e) =>
            {
                if (!CursorIsOver(scroller)) RemoveTabPlaceholder();
            };
            scroller.Drop += (s, e) => OnTabBarDrop(bar, group, e);
            Grid.SetColumn(scroller, 1);
            grid.Children.Add(scroller);

            var addTab = new Button
            {
                // A TextBlock, not the string "+": WPF strips the first underscore from the automation
                // name of a button whose content is a string, so "my_notes" was announced as "mynotes".
                Content = new TextBlock { Text = "+" },
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UiHelpers.AppBrush("ChevronColor"),
                Cursor = Cursors.Hand,
                Padding = new Thickness(6, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = AddMenuLabels.PlusName(group)
            };
            UiHelpers.Named(addTab, AddMenuLabels.PlusName(group));
            // Opens the Add menu rather than a name box, so a folder, a file, or a group can be added
            // from the same button. The menu is built on each click, so it sees the selected tab.
            addTab.Click += (s, e) => GroupAddMenu.Open(addTab, group, null);
            Grid.SetColumn(addTab, 2);
            grid.Children.Add(addTab);

            grid.ContextMenu = BuildGroupMenu(group, group.Active, grid);
            // The row is a drop target for groups (merge) and tabs (move in).
            EnableGroupDrop(grid, group);
            return grid;
        }

        private FrameworkElement BuildTabButton(PinnedGroup group, PinnedTab tab, int index)
        {
            bool activeTab = ReferenceEquals(tab, group.Active);
            var text = new TextBlock
            {
                Text = tab.Name,
                FontSize = 12,
                FontWeight = activeTab ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = activeTab ? UiHelpers.AppBrush("TextPrimary") : UiHelpers.AppBrush("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var underline = new Border
            {
                Height = 2,
                Margin = new Thickness(0, 2, 0, 0),
                Background = activeTab ? UiHelpers.AppBrush("AccentBrush") : Brushes.Transparent,
                CornerRadius = new CornerRadius(1)
            };
            var stack = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
            // A tab with no icon builds the same tree as before (#369).
            var icon = BuildTabIcon(tab, text.Foreground, 12);
            if (icon != null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(icon);
                row.Children.Add(text);
                stack.Children.Add(row);
            }
            else stack.Children.Add(text);
            stack.Children.Add(underline);

            var btn = new TabButton { Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = stack, Tag = "tab" };
            System.Windows.Automation.AutomationProperties.SetName(btn, tab.Name);
            System.Windows.Automation.AutomationProperties.SetItemStatus(btn, activeTab ? "Selected" : string.Empty);
            btn.ContextMenu = BuildTabMenu(group, tab, btn);

            string key = HeaderClicks.TargetKey(true, GroupsRoot(), group.FolderPath, tab.FolderPath);
            btn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    // A press WPF counts as the second of a double-click never starts a drag.
                    e.Handled = true;
                    bool openBefore;
                    if (_namePress.TryMatch(key, e.Timestamp, WinForms.SystemInformation.DoubleClickTime, out openBefore))
                    {
                        // Up for the whole call: a rename prompt's message loop can deliver the release
                        // here before the prompt returns. Afterwards it stays up only while the button
                        // is down, so a release the prompt took never leaves a later one to be swallowed.
                        _swallowTabRelease = true;
                        RunNameDoubleClick(group, tab, btn, openBefore, true);
                        if (Mouse.LeftButton != MouseButtonState.Pressed) _swallowTabRelease = false;
                        return;
                    }
                    // Not the tab the first press landed on (#368): a first press of its own.
                    _namePress.First(key, e.Timestamp, group.Expanded);
                    _tabClickOnly = btn;
                    return;
                }
                _swallowTabRelease = false;
                _tabClickOnly = null;
                // The group's state before this click, because the click opens a collapsed group.
                _namePress.First(key, e.Timestamp, group.Expanded);
                BeginMaybeDrag(btn, e);
            };
            btn.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (_swallowTabRelease) { _swallowTabRelease = false; e.Handled = true; EndMaybeDrag(); return; }
                // Only the tab the press landed on counts as a click, so releasing over a tab after
                // pressing somewhere else does not switch to it.
                if ((_maybeDrag && ReferenceEquals(_pressedSource, btn)) || ReferenceEquals(_tabClickOnly, btn))
                {
                    _tabClickOnly = null;
                    App.Groups.SetActiveTab(group, index);
                    group.Expanded = true; // clicking a tab while collapsed opens the group on that tab
                    UiState.SetExpanded("group:" + group.FolderPath, true);
                    Rebuild();
                }
                _tabClickOnly = null;
                EndMaybeDrag();
            };
            btn.MouseMove += (s, e) =>
            {
                if (!DragStarted(btn, e)) return;
                _namePress.Clear(); // a press, a drag and a drop never count as half a double-click
                try
                {
                    var data = new DataObject();
                    data.SetData(TabFormat, new TabRef { GroupFolder = group.FolderPath, TabFolder = tab.FolderPath });
                    SidebarControl.SuppressAutoHide = true;
                    // No floating ghost for tabs; the inline placeholder is the preview.
                    RunDrag(btn, data);
                }
                catch (Exception ex) { Log.Error("tab drag", ex); }
                finally { SidebarControl.SuppressAutoHide = false; RemoveTabPlaceholder(); }
            };

            return btn;
        }

        private FrameworkElement _tabPlaceholder;
        private System.Windows.Controls.Panel _tabPlaceholderBar;
        private int _tabPlaceholderIndex = -1;

        private void OnTabBarDragOver(StackPanel bar, PinnedGroup group, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetDataPresent(TabFormat))
            {
                int index = ComputeTabIndex(bar, e);
                // Only move the placeholder when the target index actually changes, so it does not jitter.
                if (index != _tabPlaceholderIndex || !ReferenceEquals(_tabPlaceholderBar, bar))
                {
                    var tr = e.Data.GetData(TabFormat) as TabRef;
                    var src = tr != null ? FindTab(tr.TabFolder) : Tuple.Create<PinnedGroup, PinnedTab>(null, null);
                    ShowTabPlaceholder(bar, index, src.Item2 != null ? src.Item2.Name : "Tab");
                }
                e.Effects = DragDropEffects.Move;
                return;
            }
            UpdateGhost(e);
            RemoveTabPlaceholder();
            if (e.Data.GetDataPresent(GroupFormat) || e.Data.GetDataPresent(PinFormat)) e.Effects = DragDropEffects.Move;
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Link; // dropping here pins (creates a shortcut)
                ShowGroupOutline(group);
            }
            else e.Effects = DragDropEffects.None;
        }

        private void OnTabBarDrop(StackPanel bar, PinnedGroup group, DragEventArgs e)
        {
            e.Handled = true;
            // Measure before the placeholder goes. The pointer is usually over the placeholder at the
            // drop, so it is the drop's target, and a position read from a removed target is not
            // where the pointer is: every drop to the right then counted as a drop on the tab's own
            // place and did nothing. ComputeTabIndex already allows for the placeholder.
            int index = ComputeTabIndex(bar, e);
            RemoveTabPlaceholder();
            if (e.Data.GetDataPresent(TabFormat))
            {
                var tr = e.Data.GetData(TabFormat) as TabRef;
                if (tr != null) DropTabAtIndex(group, index, tr);
                return;
            }
            OnGroupDrop(group, e);
        }

        // The gap among the row's tabs, dragged tab included, that the pointer is over. Tabs are measured
        // where they sit without the placeholder: it pushes the tabs after it to the right, and measuring
        // them there moved the target, which moved the placeholder back, so it flipped between two
        // places near a tab's middle (#333).
        private int ComputeTabIndex(System.Windows.Controls.Panel bar, DragEventArgs e)
        {
            double x = e.GetPosition(bar).X;
            var lefts = new List<double>();
            var widths = new List<double>();
            double shift = 0;
            foreach (var child in bar.Children)
            {
                var fe = child as FrameworkElement;
                if (fe == null) continue;
                var t = fe.Tag as string;
                if (t == "ph") { shift = fe.ActualWidth + fe.Margin.Left + fe.Margin.Right; continue; }
                if (t != "tab") continue;
                lefts.Add(fe.TranslatePoint(new Point(0, 0), bar).X - shift);
                widths.Add(fe.ActualWidth);
            }
            return TabGapAt(x, lefts, widths);
        }

        /// <summary>The gap, from 0 before the first tab to the tab count after the last, that x falls in:
        /// the number of tabs whose middle lies left of x. lefts and widths describe the tabs in order,
        /// laid out without the drag placeholder.</summary>
        internal static int TabGapAt(double x, IList<double> lefts, IList<double> widths)
        {
            int idx = 0;
            for (int i = 0; i < lefts.Count; i++)
            {
                if (x > lefts[i] + widths[i] / 2) idx++; else break;
            }
            return idx;
        }

        /// <summary>Turns a gap counted with the dragged tab still in the row into an index in the row
        /// without it, which is what the reorder inserts into. A gap to the right of the tab's old place
        /// is one less once the tab is lifted out; without this, a tab moved right landed one place too
        /// far (#333).</summary>
        internal static int TabIndexWithoutSource(int gap, int sourceIndex)
        {
            return sourceIndex >= 0 && sourceIndex < gap ? gap - 1 : gap;
        }

        internal static bool IsInside(Point p, Size size)
        {
            return p.X >= 0 && p.Y >= 0 && p.X < size.Width && p.Y < size.Height;
        }

        // False when the cursor cannot be read or the element is not on screen, so a doubtful
        // DragLeave still removes the placeholder, as it always did.
        private static bool CursorIsOver(FrameworkElement element)
        {
            try
            {
                PowerPane.Interop.NativeMethods.POINT pt;
                if (!PowerPane.Interop.NativeMethods.GetCursorPos(out pt)) return false;
                if (PresentationSource.FromVisual(element) == null) return false;
                return IsInside(element.PointFromScreen(new Point(pt.X, pt.Y)), element.RenderSize);
            }
            catch { return false; }
        }

        private void ShowTabPlaceholder(StackPanel bar, int index, string name)
        {
            RemoveTabPlaceholder();
            var ph = new Border
            {
                Tag = "ph",
                Background = UiHelpers.AppBrush("ItemHoverBackground"),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(2, 0, 2, 0),
                Child = new TextBlock
                {
                    Text = name,
                    FontSize = 12,
                    Opacity = 0.6,
                    Foreground = UiHelpers.AppBrush("TextPrimary"),
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            int insertAt = Math.Min(index, bar.Children.Count);
            bar.Children.Insert(insertAt, ph);
            _tabPlaceholder = ph;
            _tabPlaceholderBar = bar;
            _tabPlaceholderIndex = index;
        }

        private void RemoveTabPlaceholder()
        {
            if (_tabPlaceholder != null && _tabPlaceholderBar != null && _tabPlaceholderBar.Children.Contains(_tabPlaceholder))
                _tabPlaceholderBar.Children.Remove(_tabPlaceholder);
            _tabPlaceholder = null;
            _tabPlaceholderBar = null;
            _tabPlaceholderIndex = -1;
        }

        private void DropTabAtIndex(PinnedGroup destGroup, int index, TabRef tr)
        {
            var src = FindTab(tr.TabFolder);
            if (src.Item2 == null) return;
            if (ReferenceEquals(src.Item1, destGroup))
            {
                // The row measured only the tabs it draws, so the place is found among those (#420).
                index = TabIndexWithoutSource(index, destGroup.VisibleTabs.IndexOf(src.Item2));
                var ordered = GroupStore.PlaceAmongShown(destGroup.Tabs, src.Item2, index);
                if (ordered == null) return; // dropped where it was: nothing to rename or rebuild
                App.Groups.PostEdit(store => store.ReorderTabs(destGroup, ordered));
            }
            else
            {
                var srcTab = src.Item2;
                App.Groups.PostEdit(store => store.MoveTabToGroup(srcTab, destGroup));
            }
        }

        // ---- group drag (header / row) ----
        /// <param name="ignore">A press whose original source this returns true for never arms a drag:
        /// the "+" button inside a single-tab header (#368).</param>
        private void WireGroupDrag(FrameworkElement source, PinnedGroup group, Func<DependencyObject, bool> ignore = null)
        {
            source.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) return;
                if (ignore != null && ignore(e.OriginalSource as DependencyObject)) return;
                BeginMaybeDrag(source, e);
            };
            source.PreviewMouseLeftButtonUp += (s, e) => EndMaybeDrag();
            source.MouseMove += (s, e) =>
            {
                if (!DragStarted(source, e)) return;
                _namePress.Clear();
                try
                {
                    var data = new DataObject();
                    data.SetData(GroupFormat, new GroupRef { FolderPath = group.FolderPath });
                    StartGhost(source, e);
                    RunDrag(source, data);
                }
                catch (Exception ex) { Log.Error("group drag", ex); }
                finally { EndGhost(); }
            };
        }

        private void EnableGroupDrop(FrameworkElement target, PinnedGroup group)
        {
            target.AllowDrop = true;
            target.DragOver += (s, e) =>
            {
                UpdateGhost(e);
                if (e.Data.GetDataPresent(GroupFormat))
                {
                    // Top third inserts before, bottom third inserts after (with a line), the middle
                    // merges the dragged group in as tabs.
                    double y = e.GetPosition(target).Y, h = Math.Max(1, target.ActualHeight);
                    if (y < h * 0.33) Adorner(target).Update(1);
                    else if (y > h * 0.66) Adorner(target).Update(h - 1);
                    else HideAdorner(target);
                    e.Effects = DragDropEffects.Move;
                }
                else
                {
                    HideAdorner(target);
                    if (e.Data.GetDataPresent(TabFormat) || e.Data.GetDataPresent(PinFormat)) e.Effects = DragDropEffects.Move;
                    else if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        e.Effects = DragDropEffects.Link; // dropping here pins (creates a shortcut)
                        ShowGroupOutline(group);
                    }
                    else e.Effects = DragDropEffects.None;
                }
                e.Handled = true;
            };
            target.DragLeave += (s, e) => HideAdorner(target);
            target.Drop += (s, e) =>
            {
                e.Handled = true;
                HideAdorner(target);
                if (e.Data.GetDataPresent(GroupFormat))
                {
                    var gr = e.Data.GetData(GroupFormat) as GroupRef;
                    var src = App.Groups.Groups.FirstOrDefault(g => gr != null && string.Equals(g.FolderPath, gr.FolderPath, StringComparison.OrdinalIgnoreCase));
                    if (src == null || ReferenceEquals(src, group)) return;
                    double y = e.GetPosition(target).Y, h = Math.Max(1, target.ActualHeight);
                    if (y >= h * 0.33 && y <= h * 0.66) App.Groups.PostEdit(store => store.MergeGroups(src, group));
                    else ReorderGroupRelative(src, group, y > h * 0.66);
                    return;
                }
                OnGroupDrop(group, e);
            };
        }

        private void ReorderGroupRelative(PinnedGroup dragged, PinnedGroup target, bool after)
        {
            var ordered = App.Groups.Groups.ToList();
            ordered.Remove(dragged);
            int idx = ordered.FindIndex(g => ReferenceEquals(g, target));
            if (idx < 0) return;
            ordered.Insert(after ? idx + 1 : idx, dragged);
            App.Groups.PostEdit(store => store.ReorderGroups(ordered));
        }

        private void OnGroupDrop(PinnedGroup group, DragEventArgs e)
        {
            try
            {
                if (e.Data.GetDataPresent(GroupFormat))
                {
                    var gr = e.Data.GetData(GroupFormat) as GroupRef;
                    var src = App.Groups.Groups.FirstOrDefault(g => string.Equals(g.FolderPath, gr.FolderPath, StringComparison.OrdinalIgnoreCase));
                    if (src != null && !ReferenceEquals(src, group)) App.Groups.PostEdit(store => store.MergeGroups(src, group));
                    return;
                }
                if (e.Data.GetDataPresent(TabFormat))
                {
                    var tr = e.Data.GetData(TabFormat) as TabRef;
                    var src = FindTab(tr.TabFolder);
                    if (src.Item2 != null && !ReferenceEquals(src.Item1, group))
                    {
                        var srcTab = src.Item2;
                        App.Groups.PostEdit(store => store.MoveTabToGroup(srcTab, group));
                    }
                    return;
                }
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // Dropping on a group header/tab row pins the items (files or folders).
                    PinPaths(group, e.Data.GetData(DataFormats.FileDrop) as string[]);
                    return;
                }
                if (e.Data.GetDataPresent(PinFormat))
                {
                    var pr = e.Data.GetData(PinFormat) as PinRef;
                    if (pr != null) MovePinToTabEnd(pr.LinkPath, group.Active);
                }
            }
            catch (Exception ex) { Log.Error("group drop", ex); }
        }

        /// <summary>Remember the element a press landed on and start watching for a drag.</summary>
        private void BeginMaybeDrag(object source, MouseButtonEventArgs e)
        {
            _pressedSource = source;
            _dragStart = e.GetPosition(null);
            _maybeDrag = true;
        }

        /// <summary>True once the pointer has travelled far enough for the press on this element to be a drag.</summary>
        private bool DragStarted(object source, MouseEventArgs e)
        {
            if (!_maybeDrag || !ReferenceEquals(_pressedSource, source)) return false;
            if (e.LeftButton != MouseButtonState.Pressed) { _maybeDrag = false; return false; }
            var p = e.GetPosition(null);
            if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
            _maybeDrag = false;
            return true;
        }

        private void EndMaybeDrag() { _maybeDrag = false; _pressedSource = null; }

        // Every drag the pane starts goes through here, so a freeze line written during one says "step drag"
        // (#375). Posted work was seen not to run between the move that starts the drag and the next move. A
        // drag held still there reads as a freeze, though the pane and Explorer still answer sent messages.
        private static void RunDrag(DependencyObject source, DataObject data)
        {
            string step = UiStep.Enter("drag");
            try { DragDrop.DoDragDrop(source, data, DragDropEffects.Move); }
            finally { UiStep.Leave(step); }
        }

        // ---- pins ----
        private void WirePinDragSource(FrameworkElement source, PinnedFolder pin)
        {
            source.PreviewMouseLeftButtonDown += (s, e) => BeginMaybeDrag(source, e);
            source.PreviewMouseLeftButtonUp += (s, e) => EndMaybeDrag();
            source.MouseMove += (s, e) =>
            {
                if (!DragStarted(source, e)) return;
                try
                {
                    var data = new DataObject();
                    data.SetData(PinFormat, new PinRef { LinkPath = pin.LinkPath });
                    StartGhost(source, e);
                    RunDrag(source, data);
                }
                catch (Exception ex) { Log.Error("pin drag", ex); }
                finally { EndGhost(); }
            };
        }

        private void EnableItemsDrop(StackPanel items, PinnedGroup group)
        {
            items.AllowDrop = true;
            items.DragOver += (s, e) =>
            {
                e.Handled = true;
                UpdateGhost(e);
                if (e.Data.GetDataPresent(GroupFormat))
                {
                    // Dropping a group over the body of another group reorders it just after.
                    Adorner(items).Update(items.ActualHeight > 0 ? items.ActualHeight - 1 : 0);
                    e.Effects = DragDropEffects.Move;
                    return;
                }
                if (e.Data.GetDataPresent(TabFormat)) { e.Effects = DragDropEffects.None; return; }
                int index; double lineY;
                ComputeItemDrop(items, e, out index, out lineY);
                bool fileDrag = e.Data.GetDataPresent(DataFormats.FileDrop);
                // A file drag from Explorer says in words that the drop adds a pin (#329); the line
                // replaces any row hint, since a row that passed the drag on is not taking it.
                if (fileDrag) FolderTreeNode.ClearDropHighlight();
                Adorner(items).Update(lineY, fileDrag ? DropIntent.AddLabel(PinTargetName(group)) : null);
                // Reordering a pin is a move; a FileDrop between rows pins there (creates a shortcut).
                e.Effects = e.Data.GetDataPresent(PinFormat) ? DragDropEffects.Move : DragDropEffects.Link;
            };
            items.DragLeave += (s, e) => HideAdorner(items);
            items.Drop += (s, e) =>
            {
                HideAdorner(items);
                e.Handled = true;
                if (e.Data.GetDataPresent(GroupFormat))
                {
                    var gr = e.Data.GetData(GroupFormat) as GroupRef;
                    var src = App.Groups.Groups.FirstOrDefault(g => gr != null && string.Equals(g.FolderPath, gr.FolderPath, StringComparison.OrdinalIgnoreCase));
                    if (src != null && !ReferenceEquals(src, group)) ReorderGroupRelative(src, group, true);
                    return;
                }
                int index; double lineY;
                ComputeItemDrop(items, e, out index, out lineY);
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // Pin files or folders at the drop line. Verification and .lnk writes run on the
                    // worker so a slow source volume cannot stall the input-attached UI thread.
                    FolderTreeNode.ClearDropHighlight();
                    var dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
                    var tab = group.Active;
                    int at = index;
                    App.Groups.PostEdit(store =>
                    {
                        try
                        {
                            foreach (var path in dropped ?? new string[0])
                                if (PathIsReal(path)) { store.AddPinAtIndex(tab, path, at); at++; }
                        }
                        catch (Exception ex) { Log.Error("pin at index", ex); }
                    });
                    return;
                }
                if (e.Data.GetDataPresent(PinFormat))
                {
                    var pr = e.Data.GetData(PinFormat) as PinRef;
                    if (pr != null) MovePinToIndex(pr.LinkPath, group.Active, index);
                }
            };
        }

        private void ComputeItemDrop(StackPanel items, DragEventArgs e, out int index, out double lineY)
        {
            double y = e.GetPosition(items).Y;
            index = items.Children.Count;
            lineY = items.ActualHeight > 0 ? items.ActualHeight - 1 : 0;
            for (int i = 0; i < items.Children.Count; i++)
            {
                var child = items.Children[i] as FrameworkElement;
                if (child == null) continue;
                double top = child.TranslatePoint(new Point(0, 0), items).Y;
                // An expanded pin is its row plus its subfolders. The middle of the row, not of the
                // whole subtree, splits before from after: otherwise the lower half of the row, where
                // a split row passes a file drag on (#329), drew the line above the pin.
                var node = child as FolderTreeNode;
                double rowHeight = node != null && node.Row.ActualHeight > 0 ? node.Row.ActualHeight : child.ActualHeight;
                double mid = top + rowHeight / 2;
                if (y < mid) { index = i; lineY = top; return; }
            }
        }

        private void MovePinToIndex(string linkPath, PinnedTab destTab, int index)
        {
            var hit = FindPin(linkPath);
            if (hit.Item2 == null || destTab == null) return;
            // Compared by folder, not by object: a scan that lands before the pane redraws gives the
            // same tab a new object, and a drag within the tab must not turn into a move to another
            // tab, which would append the pin unpinned (#301 review).
            if (!string.Equals(hit.Item1.FolderPath, destTab.FolderPath, StringComparison.OrdinalIgnoreCase))
            {
                var folder = hit.Item2;
                // A pin dropped at a line on a sorted tab goes in at that line, in the order shown,
                // and the tab becomes Manual (#241). A manual tab keeps its append-at-end behavior,
                // except that a drop inside its pinned-to-top band goes in there and is pinned (#301).
                if (destTab.SortMode != PinSortMode.Manual || index < destTab.Items.Count(p => p.PinnedToTop))
                    App.Groups.PostEdit(store => store.MovePinToTabAt(folder, destTab, index));
                else
                    App.Groups.PostEdit(store => store.MovePinToTab(folder, destTab));
                return;
            }
            // The index counts the dragged row too. A drop that leaves the order as it is posts
            // nothing, so it never turns a sorted tab to Manual. The line also decides whether the
            // pin is pinned to top: dropped below the band it is unpinned, and dropped into the band
            // it is pinned, as pinned tabs behave in a browser (#301).
            var ordered = PinSorter.PlaceAtLineInBands(hit.Item1.Items, hit.Item2, index);
            if (ordered == null) return;
            var sameTab = hit.Item1;
            App.Groups.PostEdit(store => store.ReorderPins(sameTab, ordered));
        }

        private void MovePinToTabEnd(string linkPath, PinnedTab destTab)
        {
            var hit = FindPin(linkPath);
            if (hit.Item2 != null && destTab != null)
            {
                var folder = hit.Item2;
                App.Groups.PostEdit(store => store.MovePinToTab(folder, destTab));
            }
        }

        private static Tuple<PinnedTab, PinnedFolder> FindPin(string linkPath)
        {
            foreach (var g in App.Groups.Groups)
                foreach (var t in g.Tabs)
                {
                    var hit = t.Items.FirstOrDefault(p => string.Equals(p.LinkPath, linkPath, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) return Tuple.Create(t, hit);
                }
            return Tuple.Create<PinnedTab, PinnedFolder>(null, null);
        }

        private static Tuple<PinnedGroup, PinnedTab> FindTab(string tabFolder)
        {
            foreach (var g in App.Groups.Groups)
            {
                var t = g.Tabs.FirstOrDefault(x => string.Equals(x.FolderPath, tabFolder, StringComparison.OrdinalIgnoreCase));
                if (t != null) return Tuple.Create(g, t);
            }
            return Tuple.Create<PinnedGroup, PinnedTab>(null, null);
        }

        // ---- menus ----
        private ContextMenu BuildGroupMenu(PinnedGroup group, PinnedTab activeTab, FrameworkElement owner)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Rename", () => RenameGroupOrTab(group, activeTab, owner)));
            menu.Items.Add(BuildExpandItem(group, menu));
            menu.Items.Add(new Separator());
            // The same entries as the "+" button's menu, each naming its target. Prompts open next to
            // the control this menu belongs to, read when an entry is chosen.
            GroupAddMenu.AddGroupMenuEntries(menu, group, activeTab, owner);
            // A group that shows one tab has no tab row, so this header menu is the only menu that tab
            // has. With several tabs, sorting is chosen per tab from the tab's own menu. "Hide tab" is
            // left out here, because it would hide the whole group in one step (#420).
            if (group.VisibleTabs.Count == 1)
            {
                menu.Items.Add(BuildSortMenu(group.Active));
                AddStyleMenus(menu, group.Active);
            }
            menu.Items.Add(Item("Duplicate group", () => App.Groups.PostEdit(store => store.DuplicateGroup(group))));
            menu.Items.Add(Item("Move up", () => App.Groups.PostEdit(store => store.MoveGroup(group, -1))));
            menu.Items.Add(Item("Move down", () => App.Groups.PostEdit(store => store.MoveGroup(group, +1))));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Delete group", () => ConfirmDeleteGroup(group)));
            return menu;
        }

        private ContextMenu BuildTabMenu(PinnedGroup group, PinnedTab tab, FrameworkElement owner)
        {
            var menu = new ContextMenu();
            menu.Items.Add(Item("Rename tab", () => RenameTab(group, tab, owner)));
            menu.Items.Add(BuildExpandItem(group, menu));
            menu.Items.Add(new Separator());
            // These land in the tab that was right-clicked, not the group's active tab: a group with
            // several tabs otherwise has no way to add a pin anywhere but the narrow strip past the
            // last tab, which always targets whichever tab happened to be active.
            GroupAddMenu.AddTabMenuEntries(menu, group, tab, owner);
            menu.Items.Add(BuildSortMenu(tab));
            AddStyleMenus(menu, tab);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Duplicate tab", () => App.Groups.PostEdit(store => store.DuplicateTab(group, tab))));
            menu.Items.Add(Item("Move tab left", () => App.Groups.PostEdit(store => store.MoveTab(group, tab, -1))));
            menu.Items.Add(Item("Move tab right", () => App.Groups.PostEdit(store => store.MoveTab(group, tab, +1))));
            menu.Items.Add(Item("Make tab its own group", () => App.Groups.PostEdit(store => store.MoveTabToNewGroup(group, tab))));
            // Sends this one tab to another profile, where it becomes a group of its own (#341).
            // Settings moves whole groups, which took tabs nobody meant to move (#339).
            var moveTo = new MenuItem { Header = "Move to profile" };
            var copyTo = new MenuItem { Header = "Copy to profile" };
            Action<string> move = root => App.Groups.PostEdit(store => store.SendTabToProfile(group, tab, root, false));
            Action<string> copy = root => App.Groups.PostEdit(store => store.SendTabToProfile(group, tab, root, true));
            // The tab row is built with the pane, so the profile lists are filled again each time the
            // menu opens: a profile added, renamed or given another folder since then is current.
            Action fill = () =>
            {
                FillProfileSubmenu(moveTo, App.Settings, move);
                FillProfileSubmenu(copyTo, App.Settings, copy);
            };
            fill();
            menu.Opened += (s, e) => fill();
            menu.Items.Add(moveTo);
            menu.Items.Add(copyTo);
            menu.Items.Add(new Separator());
            // The pane has no way back to a hidden tab, so the entry says where it can be shown again.
            var hide = Item("Hide tab", () => App.Groups.PostEdit(store => store.SetTabHidden(group, tab, true)));
            hide.ToolTip = "Show it again in Settings, under Groups & profiles";
            menu.Items.Add(hide);
            menu.Items.Add(Item("Delete tab", () => ConfirmDeleteTab(group, tab)));
            return menu;
        }

        /// <summary>Fills a submenu with one entry per profile a tab can go to (#341), or one greyed
        /// "No other profile" entry when there is none, so the submenu can still open and be filled
        /// again later. Each entry's groups folder comes from settings in memory, so choosing it
        /// touches no disk on the UI thread.</summary>
        internal static void FillProfileSubmenu(MenuItem item, SettingsStore settings, Action<string> send)
        {
            item.Items.Clear();
            if (settings != null)
            {
                var s = settings.Current;
                foreach (var p in GroupStore.ProfileTargets(s.Profiles, s.ActiveProfileIndex, settings.ExpandedGroupsPathFor))
                {
                    string root = settings.ExpandedGroupsPathFor(p);
                    item.Items.Add(Item(AddMenuLabels.EscapeAccessKeys(p.Name), () => send(root)));
                }
            }
            if (item.Items.Count == 0) item.Items.Add(new MenuItem { Header = "No other profile", IsEnabled = false });
        }

        // The "Sort pins" submenu for one tab (#241). The pane rebuilds on GroupsChanged, so the
        // check mark reads the mode the tab has when the menu is built.
        // ---- tab icons and colours (#369) ----

        /// <summary>The brush for a tab's icon, worked out at build time from the current theme and never
        /// kept across a rebuild, so a theme switch redraws it. Under a contrast theme the stored colour
        /// is ignored and the icon takes primary text, keeping its shape. Null when nothing is drawn.</summary>
        private static Brush TabIconBrushFor(PinnedTab tab, Brush labelBrush)
        {
            bool dark = App.Theme != null && App.Theme.IsDark;
            bool hc = App.Theme != null && App.Theme.IsHighContrast;
            var colour = TabColors.Find(tab.ColorName);
            switch (TabStyle.ResolveIconColor(TabIcons.Find(tab.IconId) != null, tab.ColorName, dark, hc))
            {
                case TabIconBrush.PaletteLight: return Frozen(colour.Light);
                case TabIconBrush.PaletteDark: return Frozen(colour.Dark);
                case TabIconBrush.Label: return hc ? UiHelpers.AppBrush("TextPrimary") : labelBrush;
                default: return null;
            }
        }

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>The icon drawn left of a tab's name, or null when the tab has none. It reads only the
        /// style the scan already loaded, never the disk. It is decorative: the tab's own peer carries
        /// the name, so a screen reader never reads the glyph's code point.</summary>
        private static FrameworkElement BuildTabIcon(PinnedTab tab, Brush labelBrush, double size)
        {
            var icon = TabIcons.Find(tab.IconId);
            if (icon == null) return null;
            var brush = TabIconBrushFor(tab, labelBrush);
            if (brush == null) return null;
            return new DecorativeGlyph
            {
                Text = icon.Glyph,
                FontFamily = UiHelpers.IconFont(),
                FontSize = size,
                Foreground = brush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
        }

        /// <summary>A glyph UI Automation never sees: with no peer, the tab is announced by its name
        /// alone.</summary>
        private sealed class DecorativeGlyph : TextBlock
        {
            protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return null; }
        }

        /// <summary>A tab in a group's tab row. A plain Border has no UI Automation peer, so UI Automation
        /// saw only the name's text. The peer reports a tab item named by AutomationProperties.Name, and
        /// ItemStatus "Selected" marks the active tab, as QuickSwitcher's result rows do (#228).</summary>
        private sealed class TabButton : Border
        {
            protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return new TabButtonPeer(this); }
        }

        private sealed class TabButtonPeer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
        {
            public TabButtonPeer(FrameworkElement owner) : base(owner) { }

            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore()
            {
                return System.Windows.Automation.Peers.AutomationControlType.TabItem;
            }

            protected override string GetClassNameCore() { return "PowerPaneTab"; }
            protected override bool IsControlElementCore() { return true; }
            protected override bool IsContentElementCore() { return true; }
        }

        /// <summary>The "Icon" and "Icon colour" submenus for one tab. Each holds one empty item until it
        /// opens, so a rebuild with no menu open builds two submenu items, not twenty-five. The colour
        /// submenu is enabled only while the tab has an icon and no contrast theme is on, and its own
        /// header says why when it is not, because a tooltip on a disabled item is easy to miss.</summary>
        private static void AddStyleMenus(ContextMenu menu, PinnedTab tab)
        {
            var icon = new MenuItem { Header = "Icon" };
            var colour = new MenuItem { Header = TabStyleMenu.ColorHeader(true, false) };
            icon.Items.Add(new MenuItem());
            colour.Items.Add(new MenuItem());
            icon.SubmenuOpened += (s, e) => { if (ReferenceEquals(e.OriginalSource, icon)) FillIconMenu(icon, tab); };
            colour.SubmenuOpened += (s, e) => { if (ReferenceEquals(e.OriginalSource, colour)) FillColorMenu(colour, tab); };
            Action state = () =>
            {
                bool hc = App.Theme != null && App.Theme.IsHighContrast;
                bool hasIcon = TabIcons.Find(tab.IconId) != null;
                colour.IsEnabled = TabStyleMenu.ColorEnabled(hasIcon, hc);
                colour.Header = TabStyleMenu.ColorHeader(hasIcon, hc);
            };
            state();
            menu.Opened += (s, e) => state();
            menu.Items.Add(icon);
            menu.Items.Add(colour);
        }

        private static void FillIconMenu(MenuItem parent, PinnedTab tab)
        {
            parent.Items.Clear();
            var current = TabIcons.Find(tab.IconId);
            parent.Items.Add(StyleChoice("None", null, null, current == null, () => PostStyle(tab, TabStyleField.Icon, null)));
            parent.Items.Add(new Separator());
            foreach (var info in TabIcons.All)
            {
                var i = info;
                parent.Items.Add(StyleChoice(i.DisplayName, i.Glyph, null, current != null && current.Id == i.Id,
                    () => PostStyle(tab, TabStyleField.Icon, i.Id)));
            }
        }

        private static void FillColorMenu(MenuItem parent, PinnedTab tab)
        {
            parent.Items.Clear();
            bool dark = App.Theme != null && App.Theme.IsDark;
            var current = TabColors.Find(tab.ColorName);
            parent.Items.Add(StyleChoice("None", null, null, current == null, () => PostStyle(tab, TabStyleField.Color, null)));
            parent.Items.Add(new Separator());
            foreach (var info in TabColors.All)
            {
                var c = info;
                parent.Items.Add(StyleChoice(c.Name, "\uE91F", Frozen(dark ? c.Dark : c.Light), current != null && current.Name == c.Name,
                    () => PostStyle(tab, TabStyleField.Color, c.Name)));
            }
        }

        // One choice in an icon or colour submenu. The header shows the glyph or a swatch beside the name,
        // so the automation name is set from the name alone. The check glyph and IsChecked follow
        // SortChoice: the pane's template draws no check of its own.
        private static MenuItem StyleChoice(string name, string glyph, Brush glyphBrush, bool isCurrent, Action choose)
        {
            object header = name;
            if (glyph != null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var g = new TextBlock { Text = glyph, FontFamily = UiHelpers.IconFont(), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                if (glyphBrush != null) g.Foreground = glyphBrush;
                row.Children.Add(g);
                row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
                header = row;
            }
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = isCurrent };
            System.Windows.Automation.AutomationProperties.SetName(mi, name);
            if (isCurrent)
                mi.Icon = new TextBlock { Text = "\uE73E", FontFamily = UiHelpers.IconFont(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            mi.Click += (s, e) => { try { choose(); } catch (Exception ex) { Log.Error("menu action", ex); } };
            return mi;
        }

        // Every style edit goes through the store's worker, one field at a time.
        private static void PostStyle(PinnedTab tab, TabStyleField field, string value)
        {
            App.Groups.PostEdit(store => store.SetTabStyle(tab, field, value));
        }

        private static MenuItem BuildSortMenu(PinnedTab tab)
        {
            return BuildSortMenu(tab.SortMode,
                mode => App.Groups.PostEdit(store => store.SetPinSort(tab, mode)),
                () => App.Groups.PostEdit(store => store.SortPinsOnce(tab)));
        }

        internal static MenuItem BuildSortMenu(PinSortMode current, Action<PinSortMode> setMode, Action sortOnce)
        {
            var sort = new MenuItem { Header = "Sort pins" };
            sort.Items.Add(SortChoice("Manual order", PinSortMode.Manual, current, setMode));
            sort.Items.Add(SortChoice("A to Z (keep sorted)", PinSortMode.Name, current, setMode));
            sort.Items.Add(SortChoice("Recently added (keep sorted)", PinSortMode.Recent, current, setMode));
            sort.Items.Add(new Separator());
            // Never checked: it writes the order once and leaves the tab in Manual.
            sort.Items.Add(Item("Sort A to Z once", sortOnce));
            return sort;
        }

        private static MenuItem SortChoice(string header, PinSortMode mode, PinSortMode current, Action<PinSortMode> setMode)
        {
            var mi = Item(header, () => setMode(mode));
            // The pane's template draws no check of its own, so the glyph below is what people see.
            // IsChecked is what UI Automation reports, so a screen reader can tell which mode is on.
            mi.IsCheckable = true;
            mi.IsChecked = mode == current;
            if (mode == current)
                mi.Icon = new TextBlock { Text = "\uE73E", FontFamily = UiHelpers.IconFont(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            return mi;
        }

        /// <summary>
        /// Point a pin somewhere else without removing and re-pinning it. A pin whose target moved, or
        /// was captured wrongly in the first place, keeps its name and its place in the group and only
        /// its destination changes. The text is taken as typed, because a share that is offline right
        /// now is still the path that was meant.
        /// </summary>
        private void EditPinPath(PinnedFolder pin, FrameworkElement owner)
        {
            try
            {
                if (pin == null || string.IsNullOrEmpty(pin.LinkPath)) return;
                // IsFile comes from the background probe cache (see LoadPins), never a live disk check
                // here, so choosing the picker never risks the same input-queue freeze that drove that
                // design in the first place.
                Func<string, string> browse = pin.IsFile
                    ? (Func<string, string>)BrowseForFile
                    : BrowseForFolder;
                var typed = AnchoredPrompt.Ask(owner, new PromptOptions { Title = "Edit path", Initial = pin.TargetPath ?? "", Browse = browse });
                if (typed == null) return;
                typed = typed.Trim().Trim('"');
                if (typed.Length == 0) return;
                // The prompt pumps messages, so the profile can change while it is open, and this pin
                // would then belong to the profile just left (#68).
                if (App.Groups == null || !App.Groups.IsCurrent(pin.LinkPath)) return;

                var settings = App.Settings;
                // An unchanged path is the store's to notice: this row can still show the target from
                // before an earlier edit, and typing that target again is how a person takes it back.
                PostPinTarget(pin, typed, settings == null ? null : settings.Current.ActiveProfile);
            }
            catch (Exception ex) { Log.Error("edit the path of '" + (pin == null ? "" : pin.DisplayName) + "'", ex); }
        }

        // The write and its rescan go to the worker (#379), because the target may be on a share that
        // does not answer. Static, so the posted work holds no section or control (#69).
        private static void PostPinTarget(PinnedFolder pin, string target, Profile profile)
        {
            var name = pin.DisplayName;
            App.Groups.PostEdit(store =>
            {
                string leftTarget;
                if (store.SetPinTarget(pin, target, out leftTarget))
                    WorkQueue.PostUI(() => PinTargetWritten(name, profile, leftTarget, target));
            });
        }

        // Back on the UI thread, after a write that worked.
        private static void PinTargetWritten(string name, Profile profile, string leftTarget, string newTarget)
        {
            try
            {
                Log.Info("pin \"" + name + "\" now points at " + newTarget + ".");
                ApplyMovedShortcut(profile, leftTarget, newTarget);
            }
            catch (Exception ex) { Log.Error("edit the path of '" + name + "'", ex); }
        }

        /// <summary>"Assign shortcut" for a folder pin (#299): None and the numbers 1 to 9, with the
        /// number this folder holds checked. A number another folder holds names it, and choosing it
        /// moves the number here. Null while pin shortcuts are off, so the menu does not grow for
        /// people who never turned them on. The key belongs to the folder, so two pins of one folder
        /// show the same number.</summary>
        private static MenuItem BuildPinShortcutSubmenu(PinnedFolder pin)
        {
            var settings = App.Settings;
            var s = settings == null ? null : settings.Current;
            if (s == null || !s.PinHotkeys || pin == null || string.IsNullOrWhiteSpace(pin.TargetPath)) return null;
            var profile = s.ActiveProfile;
            if (profile == null) return null;

            var entries = profile.PinHotkeys;
            int mine = PinHotkeyModel.SlotOf(entries, pin.TargetPath);
            var sub = new MenuItem { Header = "Assign shortcut" };
            var none = new MenuItem { Header = "None", IsCheckable = true, IsChecked = mine == 0 };
            MarkCurrent(none, mine == 0);
            none.Click += (x, e) => SetPinShortcut(profile, pin.TargetPath, 0);
            sub.Items.Add(none);
            for (int slot = PinHotkeyModel.FirstSlot; slot <= PinHotkeyModel.LastSlot; slot++)
            {
                int n = slot;
                string header = PinHotkeyModel.SlotLabel(s.PinHotkeyModifiers, n);
                var holder = PinHotkeyModel.TargetOf(entries, n);
                if (holder != null && n != mine) header += "  (" + PinHotkeyLabel(holder) + ")";
                var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = n == mine };
                MarkCurrent(item, n == mine);
                item.Click += (x, e) => SetPinShortcut(profile, pin.TargetPath, n);
                sub.Items.Add(item);
            }
            return sub;
        }

        // The pane's menu template draws no check, so the current number gets the glyph SortChoice
        // uses; IsChecked stays set for UI Automation.
        private static void MarkCurrent(MenuItem item, bool current)
        {
            if (current)
                item.Icon = new TextBlock { Text = "\uE73E", FontFamily = UiHelpers.IconFont(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        }

        // The name a person knows a folder by: the first pin pointing at it, or its folder name.
        internal static string PinHotkeyLabel(string target)
        {
            if (App.Groups != null)
                foreach (var g in App.Groups.Groups)
                    foreach (var t in g.Tabs)
                        foreach (var p in t.Items)
                            if (!p.IsFile && PinPickerModel.PathKey(p.TargetPath) == PinPickerModel.PathKey(target)) return p.DisplayName;
            try
            {
                var leaf = System.IO.Path.GetFileName((target ?? string.Empty).TrimEnd('\\', '/'));
                return string.IsNullOrEmpty(leaf) ? target : leaf;
            }
            catch (ArgumentException) { return target; }
        }

        private static void SetPinShortcut(Profile profile, string target, int slot)
        {
            var settings = App.Settings;
            if (settings == null || profile == null) return;
            // The menu was built for one profile; a switch since then must not write into another.
            if (!ReferenceEquals(settings.Current.ActiveProfile, profile)) return;
            profile.PinHotkeys = slot == 0
                ? PinHotkeyModel.Unassign(profile.PinHotkeys, PinHotkeyModel.SlotOf(profile.PinHotkeys, target))
                : PinHotkeyModel.Assign(profile.PinHotkeys, slot, target);
            settings.Save();   // re-registers the keys through App.ApplyHotkeys
        }

        // A pin shortcut belongs to a folder, so when Edit path points a pin at another folder the
        // key follows it (#299). leftTarget is null when another pin still points at the old folder,
        // and the key then stays there (see GroupStore.SetPinTarget).
        private static void ApplyMovedShortcut(Profile profile, string leftTarget, string newTarget)
        {
            var settings = App.Settings;
            if (settings == null || profile == null) return;
            // The edit was made in one profile; a switch since then must not write into another.
            if (!ReferenceEquals(settings.Current.ActiveProfile, profile)) return;
            if (PinHotkeyModel.SlotOf(profile.PinHotkeys, leftTarget) == 0) return;
            profile.PinHotkeys = PinHotkeyModel.MigrateTarget(profile.PinHotkeys, leftTarget, newTarget);
            settings.Save();
        }

        private ContextMenu BuildPinMenu(PinnedGroup group, PinnedTab tab, PinnedFolder pin, FrameworkElement owner)
        {
            var menu = new ContextMenu();
            if (pin.IsFile)
            {
                menu.Items.Add(Item("Open file", () => OpenPinFile(pin)));
                menu.Items.Add(Item("Open containing folder", () =>
                {
                    try
                    {
                        var d = System.IO.Path.GetDirectoryName(pin.TargetPath);
                        if (!string.IsNullOrEmpty(d)) _navigate(d);
                    }
                    catch (Exception ex) { Log.Error("open containing folder", ex); }
                }));
            }
            else
            {
                menu.Items.Add(Item("Open", () => { if (pin.Exists) _navigate(pin.TargetPath); }));
                menu.Items.Add(Item("Open in new window", () => ExplorerNavigator.OpenNewWindowAsync(pin.TargetPath)));
                var quickActions = BuildQuickActionsSubmenu(pin.TargetPath);
                if (quickActions != null) menu.Items.Add(quickActions);
                var shortcut = BuildPinShortcutSubmenu(pin);
                if (shortcut != null) menu.Items.Add(shortcut);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename", () => { var v = AnchoredPrompt.Ask(owner, new PromptOptions { Title = "Rename pin", Initial = pin.DisplayName }); if (v != null) App.Groups.PostEdit(store => store.RenamePin(pin, v)); }));
            menu.Items.Add(Item("Edit path", () => EditPinPath(pin, owner)));
            menu.Items.Add(new Separator());

            var moveTo = new MenuItem { Header = "Move to group" };
            foreach (var g in App.Groups.ShownGroups.Where(x => !ReferenceEquals(x, group)))
            {
                var dest = g;
                moveTo.Items.Add(Item(GroupStore.DisplayName(g), () => App.Groups.PostEdit(store => store.MovePinToGroup(pin, dest))));
            }
            if (moveTo.Items.Count == 0) moveTo.IsEnabled = false;
            menu.Items.Add(moveTo);

            // "Pin to top" keeps a pin above the tab's other pins whatever the tab's order (#301).
            menu.Items.Add(pin.PinnedToTop
                ? Item("Unpin from top", () => App.Groups.PostEdit(store => store.SetPinTop(pin, false)))
                : Item("Pin to top", () => App.Groups.PostEdit(store => store.SetPinTop(pin, true))));
            menu.Items.Add(Item("Move up", () => App.Groups.PostEdit(store => store.MovePin(tab, pin, -1))));
            menu.Items.Add(Item("Move down", () => App.Groups.PostEdit(store => store.MovePin(tab, pin, +1))));
            menu.Items.Add(Item("Copy path", () => SafeClipboard(pin.TargetPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove pin", () => App.Groups.PostEdit(store => store.RemovePin(pin))));
            return menu;
        }

        /// <summary>"Quick actions" submenu for a pinned folder row (quick actions, first version): one
        /// item per enabled action, acting on this row's own folder. That folder is already known
        /// synchronously here, unlike the pane's own Quick actions section, which has to resolve "the
        /// folder the host Explorer window shows" through a COM call first -- so this still posts to
        /// WorkQueue (every action's own disk/process work must stay off the UI thread the same way)
        /// but with the folder already in hand. Null when the master switch is off or nothing is
        /// enabled, so an empty submenu never appears.</summary>
        private static MenuItem BuildQuickActionsSubmenu(string targetPath)
        {
            var settings = App.Settings != null ? App.Settings.Current : null;
            if (settings == null || settings.Sections == null || settings.QuickActions == null) return null;

            var section = settings.Sections.FirstOrDefault(x => x.Type == "quickactions");
            if (section == null || !section.Visible) return null;

            var menu = new MenuItem { Header = "Quick actions" };
            foreach (var setting in settings.QuickActions)
            {
                if (!setting.Enabled) continue;
                var def = QuickActionLibrary.Resolve(settings, setting.Id);
                if (def == null || !QuickActionLibrary.AppliesToPinnedRow(def)) continue;
                if (!QuickActionsSection.IsAvailable(def)) continue;

                var folder = targetPath;
                menu.Items.Add(Item(def.Name, () => WorkQueue.Post("quick-action", () => QuickActionRunner.Run(def, folder, null))));
            }
            return menu.Items.Count > 0 ? menu : null;
        }

        private void ConfirmDeleteGroup(PinnedGroup group)
        {
            int count = group.Tabs.Sum(t => t.Items.Count);
            if (count > 0)
            {
                var r = WinForms.MessageBox.Show(
                    DeleteGroupQuestion(count, group.Tabs.Count(t => t.Hidden)), "PowerPane",
                    WinForms.MessageBoxButtons.YesNo, WinForms.MessageBoxIcon.Warning);
                if (r != WinForms.DialogResult.Yes) return;
            }
            App.Groups.PostEdit(store => store.DeleteGroup(group));
        }

        /// <summary>Asks before a group is deleted. Hidden tabs go with it, and the pane does not show
        /// them, so the question says so (#420).</summary>
        internal static string DeleteGroupQuestion(int pins, int hiddenTabs)
        {
            var ask = "Delete this group and its " + pins + " pin(s)?";
            if (hiddenTabs == 0) return ask;
            return ask + " That includes " + (hiddenTabs == 1 ? "1 hidden tab." : hiddenTabs + " hidden tabs.");
        }

        private void ConfirmDeleteTab(PinnedGroup group, PinnedTab tab)
        {
            int count = tab.Items.Count;
            if (count > 0)
            {
                var r = WinForms.MessageBox.Show(
                    "Delete this tab and its " + count + " pin(s)?", "PowerPane",
                    WinForms.MessageBoxButtons.YesNo, WinForms.MessageBoxIcon.Warning);
                if (r != WinForms.DialogResult.Yes) return;
            }
            App.Groups.PostEdit(store => store.DeleteTab(group, tab));
        }

        private void RenameGroupOrTab(PinnedGroup group, PinnedTab tab, FrameworkElement owner)
        {
            if (group.VisibleTabs.Count == 1) RenameGroupSingle(group, owner);
            else RenameTab(group, tab, owner);
        }

        private void RenameGroupSingle(PinnedGroup group, FrameworkElement owner)
        {
            var v = AnchoredPrompt.Ask(owner, new PromptOptions
            {
                Title = "Rename",
                Initial = group.Active != null ? group.Active.Name : GroupStore.DisplayName(group),
                InputName = "New group name",
                // Only a hidden tab can hold a name already, because this group shows one tab (#420).
                Validate = GroupAddMenu.RenameTabValidator(group, group.Active)
            });
            if (v == null) return;
            // The rename moves the group's folder, and its saved open state is keyed by that folder, so
            // a collapsed group used to open again after a rename (#368). The state is copied to the new
            // key first, and a rename that fails leaves only an unused key behind.
            var dest = GroupStore.RenamedGroupPath(group, v);
            if (dest != null && !string.Equals(dest, group.FolderPath, StringComparison.OrdinalIgnoreCase))
                UiState.SetExpanded("group:" + dest, group.Expanded);
            App.Groups.PostEdit(store => store.RenameGroup(group, v));
        }

        private void RenameTab(PinnedGroup group, PinnedTab tab, FrameworkElement owner)
        {
            // The tab's own name is not a duplicate of itself, so only the other tabs count.
            var v = AnchoredPrompt.Ask(owner, new PromptOptions
            {
                Title = "Rename tab",
                Initial = tab.Name,
                InputName = "New tab name",
                Validate = GroupAddMenu.RenameTabValidator(group, tab)
            });
            if (v != null) App.Groups.PostEdit(store => store.RenameTab(tab, v));
        }

        // ---- add group affordances ----
        private void AddPlusButton(Grid header, PinnedGroup group)
        {
            var plus = new Button
            {
                // A TextBlock, not the string "+": WPF strips the first underscore from the automation
                // name of a button whose content is a string, so "my_notes" was announced as "mynotes".
                Content = new TextBlock { Text = "+" },
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Opacity = 0,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UiHelpers.AppBrush("ChevronColor"),
                Cursor = Cursors.Hand,
                Padding = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = AddMenuLabels.PlusName(group)
            };
            UiHelpers.Named(plus, AddMenuLabels.PlusName(group));
            // Hidden until the pointer is over the header, so the pane stays quiet. It also shows while
            // it has keyboard focus and while its menu is open, which the hover rule alone would hide.
            bool hovered = false, menuOpen = false;
            Action refresh = () => plus.Opacity = GroupAddMenu.PlusOpacity(hovered, plus.IsKeyboardFocused, menuOpen);
            plus.Click += (s, e) => GroupAddMenu.Open(plus, group, open => { menuOpen = open; refresh(); });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(plus, header.ColumnDefinitions.Count - 1);
            header.Children.Add(plus);
            header.MouseEnter += (s, e) => { hovered = true; refresh(); };
            header.MouseLeave += (s, e) => { hovered = false; refresh(); };
            plus.GotKeyboardFocus += (s, e) => refresh();
            plus.LostKeyboardFocus += (s, e) => refresh();
        }

        private FrameworkElement BuildAddGroupRow()
        {
            var btn = new Button
            {
                Content = "+  Add group",
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Foreground = UiHelpers.AppBrush("TextSecondary"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 12
            };
            btn.Click += (s, e) =>
            {
                var v = AnchoredPrompt.Ask(btn, new PromptOptions
                {
                    Title = "New group",
                    InputName = "New group name",
                    Validate = text => TabNameRules.Validate(text, null)
                });
                if (!string.IsNullOrWhiteSpace(v)) App.Groups.PostEdit(store => store.CreateGroup(v));
            };
            return UiHelpers.Named(btn, "Add group");
        }

        // ---- drag ghost / drop line ----
        private void StartGhost(FrameworkElement source, MouseEventArgs e)
        {
            SidebarControl.SuppressAutoHide = true;
            try
            {
                var layer = AdornerLayer.GetAdornerLayer(Root);
                if (layer == null) return;
                _grab = (Vector)e.GetPosition(source);
                _ghost = new DragGhostAdorner(Root, source, source.RenderSize);
                layer.Add(_ghost);
                _ghostLayer = layer;
            }
            catch (Exception ex) { Log.Error("start ghost", ex); }
        }

        private void UpdateGhost(DragEventArgs e)
        {
            if (_ghost == null) return;
            var p = e.GetPosition(Root);
            _ghost.SetPosition(new Point(p.X - _grab.X, p.Y - _grab.Y));
        }

        private void EndGhost()
        {
            SidebarControl.SuppressAutoHide = false;
            try { if (_ghost != null && _ghostLayer != null) _ghostLayer.Remove(_ghost); } catch { }
            _ghost = null; _ghostLayer = null;
            FolderTreeNode.ClearDropHighlight(); // no row keeps a drag highlight after any drag ends
        }

        private DropLineAdorner Adorner(FrameworkElement host)
        {
            DropLineAdorner a;
            if (_adorners.TryGetValue(host, out a)) return a;
            var layer = AdornerLayer.GetAdornerLayer(host);
            a = new DropLineAdorner(host);
            if (layer != null) layer.Add(a);
            _adorners[host] = a;
            return a;
        }

        private void HideAdorner(FrameworkElement host)
        {
            DropLineAdorner a;
            if (_adorners.TryGetValue(host, out a)) a.Hide();
        }

        // ---- helpers ----
        internal static MenuItem Item(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (s, e) => { try { action(); } catch (Exception ex) { Log.Error("menu action", ex); } };
            return mi;
        }

        internal static string PickFolder(string startFolder = null)
        {
            return FolderPicker.Pick("Pick a folder to pin", startFolder);
        }

        internal static string PickFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pick a file to pin" };
            PickerPlaces.AddTo(dlg);
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }

        // ---- Edit path Browse callbacks ----
        private static string BrowseForFolder(string current)
        {
            return FolderPicker.Pick("Pick a folder", NearestExistingFolder(current));
        }

        private static string BrowseForFile(string current)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pick a file" };
            // GetDirectoryName throws on an empty string or on stray invalid characters, both of which
            // the text box can hold if the user cleared it or typed something odd before clicking
            // Browse, so the parent folder is computed defensively rather than trusted outright.
            string parent = null;
            try { parent = System.IO.Path.GetDirectoryName(current ?? string.Empty); } catch { }
            var dir = NearestExistingFolder(parent);
            if (!string.IsNullOrEmpty(dir)) dlg.InitialDirectory = dir;
            PickerPlaces.AddTo(dlg);
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }

        /// <summary>Walk up from a path that may no longer exist to the nearest ancestor folder that
        /// does, so a picker opens somewhere useful instead of wherever it defaults to. Skipped for a
        /// UNC path: probing an unreachable share one directory at a time can hang far longer than a
        /// user will wait for a dialog to open. Each check gives up after a second, and the walk stops
        /// at the first check that times out, because a volume that does not answer will not answer
        /// one level up either. A disconnected mapped drive used to time out at every level
        /// (prisant-labs/windows-explorer-powerpane#41).</summary>
        private static string NearestExistingFolder(string path)
        {
            return NearestExistingFolder(path, null);
        }

        internal static string NearestExistingFolder(string path, Func<string, bool> exists)
        {
            if (string.IsNullOrEmpty(path)) return null;
            bool timedOut;
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
                return PathStatus.FolderExistsWithin(path, PathStatus.InteractiveProbeMs, out timedOut, exists) ? path : null;
            try
            {
                var dir = path;
                while (!string.IsNullOrEmpty(dir))
                {
                    if (PathStatus.FolderExistsWithin(dir, PathStatus.InteractiveProbeMs, out timedOut, exists)) return dir;
                    if (timedOut) return null;
                    dir = System.IO.Path.GetDirectoryName(dir);
                }
                return null;
            }
            catch { return null; }
        }

        private static void OpenPinFile(PinnedFolder pin)
        {
            Launcher.Open(pin.TargetPath);
        }

        private static void SafeClipboard(string text)
        {
            try { if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text); }
            catch (Exception ex) { Log.Error("clipboard set", ex); }
        }

        private sealed class PinRef { public string LinkPath { get; set; } }
        private sealed class GroupRef { public string FolderPath { get; set; } }
        private sealed class TabRef { public string GroupFolder { get; set; } public string TabFolder { get; set; } }
    }

    internal static class PinnedFolderExtensions
    {
        public static bool IsBrokenSafe(this PinnedFolder f) { return f == null || !f.Exists; }
    }
}
