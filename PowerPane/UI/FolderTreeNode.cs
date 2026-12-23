using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PowerPane.Interop;
using PowerPane.Services;

namespace PowerPane.UI
{
    /// <summary>Context handed to a pinned row and its subfolders: it marks the row as inside a group,
    /// which pins a drop the row passes on (#328), and lets the drop menu offer "Pin to group".</summary>
    internal sealed class PinDropContext
    {
        public string GroupName;
        public Action<string[]> PinHere;
    }

    /// <summary>
    /// A folder or file row. Folder rows can expand to reveal subfolders inline, like the native
    /// Explorer tree; file rows open their target. Children are enumerated lazily on the worker on
    /// first expand. The constructor performs no disk access at all: existence and file-vs-folder
    /// come from the caller (probe cache), so building rows can never stall the input-attached UI
    /// thread on a dead network target.
    /// </summary>
    internal sealed class FolderTreeNode : StackPanel
    {
        private readonly string _path;
        private readonly int _level;
        private readonly Action<string> _navigate;
        private readonly Border _row;
        private readonly StackPanel _children;
        private readonly RotateTransform _chevron;
        private readonly TextBlock _chevGlyph;
        private readonly PinDropContext _pinContext;
        private readonly Func<int, List<FrameworkElement>> _childProvider;
        private readonly Action _onClick;
        private readonly Image _icon;
        private bool _loaded;
        private bool _expanded;
        private readonly bool _hasChildren;

        public Border Row { get { return _row; } }

        /// <summary>The row's icon image, so a caller that supplies no <c>overrideIcon</c> (an app
        /// icon fetched separately, for instance) can bind its own real icon onto this row.</summary>
        internal Image IconImage { get { return _icon; } }

        /// <summary>The row's visible text, for the pane's filter.</summary>
        public string LabelText { get; private set; }

        /// <summary>The subtree beneath this row, for the pane's filter.</summary>
        internal StackPanel ChildrenHost { get { return _children; } }

        /// <param name="childProvider">Supplies this node's children instead of enumerating the path,
        /// for a virtual root such as This PC whose children are drives rather than subfolders. A node
        /// built this way is not a drop target, because its path names a shell folder and not a
        /// directory anything can be copied into.</param>
        /// <param name="onClick">Run instead of opening the path, for a row that stands for something
        /// the pane does rather than somewhere it goes, such as a program to start.</param>
        /// <param name="pinnedToTop">Shows a pin glyph at the row's right edge, for a pin kept above
        /// the tab's other pins (#301).</param>
        public FolderTreeNode(string display, string path, bool exists, Action<string> navigate, int level,
            bool isFile = false, ImageSource overrideIcon = null, PinDropContext pinContext = null,
            Func<int, List<FrameworkElement>> childProvider = null, Action onClick = null,
            bool pinnedToTop = false)
        {
            _path = path;
            _level = level;
            _navigate = navigate;
            _pinContext = pinContext;
            _childProvider = childProvider;
            _onClick = onClick;
            LabelText = display;

            // Optimistic: any existing folder gets an expander. Probing the directory here cost one
            // network roundtrip per row per rebuild; expanding an empty folder now just shows nothing.
            _hasChildren = !isFile && (exists || childProvider != null);
            _chevron = new RotateTransform(0);
            _chevGlyph = new TextBlock
            {
                Text = "\uE76C", // Segoe MDL2 ChevronRight, same glyph and size as the group caret
                FontFamily = UiHelpers.IconFont(),
                FontSize = 10,
                Foreground = UiHelpers.AppBrush("ChevronColor"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _chevron,
                // A row whose children are handed to it always shows its caret, because there is no
                // other sign that This PC or a browser opens out into something. A folder row keeps the
                // hover behavior: every folder has a caret and showing them all is just noise.
                Opacity = childProvider != null ? 1 : 0
            };
            var chevHit = new Border { Width = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = _chevGlyph };
            chevHit.MouseLeftButtonUp += (s, e) => { e.Handled = true; Toggle(); };
            // A middle click on the caret stays a no-op, as it was, instead of reaching the row's
            // middle-click action (#269).
            chevHit.MouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle) e.Handled = true; };
            chevHit.MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.Middle) e.Handled = true; };

            var icon = new Image
            {
                Width = 16,
                Height = 16,
                Margin = new Thickness(2, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (overrideIcon != null) icon.Source = overrideIcon;
            else IconHelper.Bind(icon, path, exists, isFile);
            _icon = icon;
            var label = new TextBlock
            {
                Text = display,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = exists ? UiHelpers.AppBrush("TextPrimary") : UiHelpers.AppBrush("BrokenLinkColor")
            };

            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(level * 14, 0, 0, 0) };
            content.Children.Add(chevHit);
            content.Children.Add(icon);
            content.Children.Add(label);
            FrameworkElement rowContent = content;
            if (pinnedToTop)
            {
                // A pinned-to-top pin shows the pin glyph at the right edge, as Explorer's own
                // navigation pane marks a pinned Quick access folder. The dock keeps the glyph in view
                // and clips a long name before it, instead of pushing the glyph off the row.
                var glyph = new TextBlock
                {
                    Text = "\uE718", // Segoe MDL2 Pin, the glyph the quick switcher uses
                    FontFamily = UiHelpers.IconFont(),
                    FontSize = 11,
                    Foreground = UiHelpers.AppBrush("TextSecondary"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                System.Windows.Automation.AutomationProperties.SetName(glyph, "Pinned to top");
                var dock = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(glyph, Dock.Right);
                dock.Children.Add(glyph);
                dock.Children.Add(content);
                rowContent = dock;
            }

            _row = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 4, 8, 4),
                Cursor = Cursors.Hand,
                Child = rowContent,
                ToolTip = exists ? path : path + "  (target not found)",
                Opacity = exists ? 1 : 0.5
            };
            _row.MouseEnter += (s, e) => { _row.Background = UiHelpers.AppBrush("ItemHoverBackground"); if (_hasChildren) _chevGlyph.Opacity = 1; };
            _row.MouseLeave += (s, e) =>
            {
                _row.Background = Brushes.Transparent;
                if (!_expanded && _childProvider == null) _chevGlyph.Opacity = 0;
            };
            // A click acts on release, and the modifiers held at that moment pick the gesture (#269).
            // The press must have begun on this same row: a click can now run a quick action, so a
            // press in blank space that is released over a row must not run anything.
            RowClick.Track(_row, gesture => OnClick(gesture, exists, isFile));
            if (level > 0 && onClick == null) _row.ContextMenu = BasicMenu(path, isFile);

            // Items dropped from Explorer onto a real folder go into it when Settings allows (#328), below.
            if (!isFile && exists && childProvider == null && onClick == null)
            {
                _row.AllowDrop = true;
                _row.DragOver += OnFileDragOver;
                _row.DragLeave += OnFileDragLeave;
                _row.Drop += OnFileDrop;
            }

            _children = new StackPanel { Visibility = Visibility.Collapsed, MaxHeight = 0 };

            Children.Add(_row);
            Children.Add(_children);

            // Restore a previously expanded subtree so it survives rebuilds, profile and window
            // switches. Gated on a confirmed-alive target: before the probe answers, expanding a
            // dead share here would enumerate it during construction. The rebuild that follows the
            // probe restores the subtree moments later.
            if (_hasChildren && UiState.GetExpanded("tree:" + _path, false)
                && (_childProvider != null || PathStatus.ConfirmedAlive(_path)))
            {
                _expanded = true;
                LoadChildren();
                _chevGlyph.Opacity = 1;
                _children.Visibility = Visibility.Visible;
                _children.MaxHeight = double.PositiveInfinity;
                _chevron.Angle = 90;
            }
        }

        // ---- external drag-drop (FileDrop from Explorer or another app) -------

        // One row holds the drop hint at a time. WPF raises DragLeave AFTER the next row's
        // DragEnter (or skips it entirely when the pointer jumps rows), which used to leave every
        // row the drag passed over stuck highlighted until the mouse hovered it again. Tracking the
        // current row centrally clears the previous row on every transition. The hint is an adorner
        // with a label (#329), not a background change, so it says what the drop will do.
        private static Border _dropHighlightRow;
        private static DropRowAdorner _dropHint;
        private static AdornerLayer _dropHintLayer;
        private static string _dropHintLabel;

        private static void HighlightDropRow(Border row, string label)
        {
            if (ReferenceEquals(_dropHighlightRow, row) && _dropHint != null
                && string.Equals(_dropHintLabel, label, StringComparison.Ordinal)) return;
            ClearDropHighlight();
            if (row == null) return;
            var layer = AdornerLayer.GetAdornerLayer(row);
            if (layer == null) return;
            _dropHint = new DropRowAdorner(row, label);
            layer.Add(_dropHint);
            _dropHintLayer = layer;
            _dropHighlightRow = row;
            _dropHintLabel = label;
        }

        /// <summary>Clear any lingering drag-over hint (safe to call any time).</summary>
        internal static void ClearDropHighlight()
        {
            if (_dropHint != null && _dropHintLayer != null)
            {
                try { _dropHintLayer.Remove(_dropHint); }
                catch (InvalidOperationException) { } // the row's pane already closed
            }
            _dropHint = null;
            _dropHintLayer = null;
            _dropHighlightRow = null;
            _dropHintLabel = null;
        }

        // Read on every drag event rather than captured when the row was built, so a change in
        // Settings applies to the next drag with no pane rebuild (#328).
        private static bool DropIntoFoldersOn
        {
            get
            {
                var s = App.Settings != null ? App.Settings.Current : null;
                return s != null && s.DropIntoFolders;
            }
        }

        private static bool AskBeforeDrop
        {
            get
            {
                var s = App.Settings != null ? App.Settings.Current : null;
                return s == null || !s.DropIntoFoldersNoAsk;
            }
        }

        /// <summary>What this row does with the drag at the pointer. A row with a pin context sits
        /// inside a group, which pins at its line whatever the row passes on; only a top-level pin
        /// has edges, because a subfolder's edges would put the group's line beside its parent.</summary>
        private RowDropAction DropActionAt(DragEventArgs e)
        {
            bool inGroup = _pinContext != null;
            var zone = DropIntent.RowZone(e.GetPosition(_row).Y, _row.ActualHeight, inGroup && _level == 0);
            return DropIntent.RowAction(DropIntoFoldersOn, inGroup, zone);
        }

        private void OnFileDragOver(object sender, DragEventArgs e)
        {
            // Internal pane drags (pins, groups, tabs) bubble up to the section's handlers.
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var action = DropActionAt(e);
            if (action == RowDropAction.PassThrough)
            {
                // Left unhandled, so the group draws its line and a drop there pins.
                if (ReferenceEquals(_dropHighlightRow, _row)) ClearDropHighlight();
                return;
            }
            e.Handled = true;
            if (action == RowDropAction.Refuse)
            {
                e.Effects = DragDropEffects.None;
                ClearDropHighlight();
                return;
            }
            var sources = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effects = FileDropOps.ComputeEffect(e.AllowedEffects, e.KeyStates, sources, _path);
            if (e.Effects == DragDropEffects.None) ClearDropHighlight();
            else HighlightDropRow(_row, DropIntent.IntoLabel(AskBeforeDrop, e.Effects, _path));
        }

        private void OnFileDragLeave(object sender, DragEventArgs e)
        {
            if (ReferenceEquals(_dropHighlightRow, _row)) ClearDropHighlight();
        }

        private void OnFileDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var action = DropActionAt(e);
            ClearDropHighlight();
            if (action == RowDropAction.PassThrough) return; // the group pins at its line
            e.Handled = true;
            _row.Background = Brushes.Transparent;
            if (action == RowDropAction.Refuse) { e.Effects = DragDropEffects.None; return; }

            var sources = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (sources == null || sources.Length == 0) return;
            var effect = FileDropOps.ComputeEffect(e.AllowedEffects, e.KeyStates, sources, _path);
            if (effect == DragDropEffects.None) { e.Effects = DragDropEffects.None; return; }

            // With "Ask before moving or copying" on, the default, every drop asks: files and folders,
            // with or without a modifier, because the person opted into changing files on disk and
            // asked to confirm each change (#328). Nothing has happened yet when the drop returns, so
            // Explorer is told so. With it off, the drop acts at once with Explorer's own rules.
            if (AskBeforeDrop)
            {
                e.Effects = DragDropEffects.None;
                ShowDropMenu(sources, effect);
                return;
            }
            var eff = effect;
            var src = sources;
            var dest = _path;
            WorkQueue.Post("file-drop", () => FileDropOps.Perform(src, dest, eff)); // shell op off the input-attached thread
        }

        private void ShowDropMenu(string[] sources, DragDropEffects effect)
        {
            string leaf = DropIntent.FolderLeaf(_path);
            var dest = _path;
            var bold = DropIntent.MenuDefault(effect);
            var menu = new ContextMenu();

            var move = MakeItem("Move into \"" + leaf + "\"", () => WorkQueue.Post("file-drop", () => FileDropOps.Perform(sources, dest, DragDropEffects.Move)));
            var copy = MakeItem("Copy into \"" + leaf + "\"", () => WorkQueue.Post("file-drop", () => FileDropOps.Perform(sources, dest, DragDropEffects.Copy)));
            var link = MakeItem("Create shortcut inside \"" + leaf + "\"", () => WorkQueue.Post("file-drop", () => FileDropOps.Perform(sources, dest, DragDropEffects.Link)));
            // Bold marks what the drop would have done without the menu: Explorer's own choice from
            // the drive and the modifier keys.
            if (bold == DragDropEffects.Move) move.FontWeight = FontWeights.SemiBold;
            else if (bold == DragDropEffects.Copy) copy.FontWeight = FontWeights.SemiBold;
            else if (bold == DragDropEffects.Link) link.FontWeight = FontWeights.SemiBold;
            menu.Items.Add(move);
            menu.Items.Add(copy);
            menu.Items.Add(link);
            if (_pinContext != null && _pinContext.PinHere != null)
                menu.Items.Add(MakeItem("Pin to \"" + _pinContext.GroupName + "\"", () => _pinContext.PinHere(sources)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeItem("Cancel", () => { }));

            SidebarControl.SuppressAutoHide = true; // keep the dock open while the menu is up
            menu.Closed += (s, e) => SidebarControl.SuppressAutoHide = false;
            menu.PlacementTarget = _row;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            // The same keyboard loan as a right-click menu, so Escape closes this one inside
            // Explorer too (#321).
            var pane = SidebarControl.Owning(_row);
            if (pane != null) pane.MenuKeyboard.BeforeOpen(menu);
            menu.IsOpen = true;
        }

        // ---- expand / children -------------------------------------------------

        private void Toggle()
        {
            _expanded = !_expanded;
            UiState.SetExpanded("tree:" + _path, _expanded);
            if (_expanded && !_loaded) LoadChildren();
            if (_expanded) _chevGlyph.Opacity = 1; // keep the caret visible while open
            UiHelpers.ToggleExpand(_children, _chevron, _expanded);
        }

        // Enumerate on the worker and add the rows on the UI thread, so expanding a slow or dead
        // folder can never freeze input. The expand animation opens to an unbounded MaxHeight, so
        // rows arriving a beat later simply appear.
        /// <summary>Rebuild a supplied-children subtree in place, keeping the node expanded. Used when
        /// the drive list changes under an open This PC node.</summary>
        public void ReloadChildren()
        {
            if (_childProvider == null || !_loaded) return;
            _children.Children.Clear();
            foreach (var c in _childProvider(_level + 1)) _children.Children.Add(c);
        }

        private void LoadChildren()
        {
            _loaded = true;
            if (_childProvider != null)
            {
                foreach (var c in _childProvider(_level + 1)) _children.Children.Add(c);
                return;
            }
            var path = _path;
            var level = _level;
            // A WeakReference, not this node's own closure, holds the way back to it: a slow or huge
            // folder (thousands of children, see #76) must never keep a detached pane's tree alive
            // just because its expand is still in flight.
            var weakSelf = new WeakReference<FolderTreeNode>(this);
            WorkQueue.Post("list-subfolders", () =>
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(path); }
                catch (Exception ex) { Log.Error("expand folder '" + path + "'", ex); return; }
                var ordered = dirs.OrderBy(d => Path.GetFileName(d), StringComparer.CurrentCultureIgnoreCase).ToList();
                WorkQueue.PostUI(() =>
                {
                    FolderTreeNode self;
                    if (!weakSelf.TryGetTarget(out self)) return; // the row's pane closed before this ran
                    // The pin context goes down the tree, so a subfolder inside a group passes a drop
                    // to the group while dropping onto folders is off, instead of refusing it (#328).
                    foreach (var d in ordered)
                        self._children.Children.Add(new FolderTreeNode(Path.GetFileName(d), d, true, self._navigate, level + 1,
                            false, null, self._pinContext));
                });
            });
        }

        /// <summary>Marks the menu entries rebuilt on every open, so they can be cleared first.</summary>
        private const string AppDefaultTag = "qp-appdefault";

        private ContextMenu BasicMenu(string path, bool isFile)
        {
            var menu = new ContextMenu();
            if (isFile)
            {
                menu.Items.Add(MakeItem("Open file", () => Open(path)));
                menu.Items.Add(MakeItem("Open containing folder", () => { try { _navigate(Path.GetDirectoryName(path)); } catch { } }));
            }
            else
            {
                menu.Items.Add(MakeItem("Open", () => _navigate(path)));
                menu.Items.Add(MakeItem("Open in new window", () => ExplorerNavigator.OpenNewWindowAsync(path)));

                // Offered only in a pane hosted by a file dialog, because that is the only time there
                // is an app for the folder to be the default of. Resolved when the menu opens rather
                // than when the row is built, since a row is built before it joins the pane's tree.
                var capturedPath = path;
                menu.Opened += (s, e) =>
                {
                    for (int i = menu.Items.Count - 1; i >= 0; i--)
                    {
                        var el = menu.Items[i] as FrameworkElement;
                        if (el != null && AppDefaultTag.Equals(el.Tag)) menu.Items.RemoveAt(i);
                    }
                    var pane = SidebarControl.Owning(_row);
                    var app = pane != null ? pane.HostApp : null;
                    if (string.IsNullOrEmpty(app) || App.AppDefaults == null) return;
                    var capturedApp = app;
                    menu.Items.Add(new Separator { Tag = AppDefaultTag });
                    var mi = MakeItem("Always start " + capturedApp + " here",
                        () => App.AppDefaults.Set(capturedApp, capturedPath));
                    mi.Tag = AppDefaultTag;
                    menu.Items.Add(mi);
                };
            }
            menu.Items.Add(MakeItem("Copy path", () => { try { Clipboard.SetText(path); } catch { } }));
            return menu;
        }

        // ---- click actions (#269) ---------------------------------------------

        /// <summary>Carries out the action the user chose for this gesture. A row that runs a program,
        /// and a row whose children are supplied (This PC), keep the click they always had: any left
        /// click runs or opens them, and a middle click does nothing. The choice is read at click time,
        /// so a change in Settings applies to the next click with no rebuild.</summary>
        private void OnClick(ClickGesture gesture, bool exists, bool isFile)
        {
            try
            {
                if (_onClick != null || _childProvider != null)
                {
                    if (gesture == ClickGesture.Middle) return;
                    if (_onClick != null) _onClick();
                    else if (exists) _navigate(_path);
                    return;
                }

                RowClick.Run(_row, gesture, _path, exists, isFile, _navigate);
            }
            catch (Exception ex) { Log.Error("row click", ex); }
        }

        private static void Open(string path) { RowClick.OpenFile(path); }

        private static MenuItem MakeItem(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (s, e) => { try { action(); } catch (Exception ex) { Log.Error("tree menu", ex); } };
            return mi;
        }
    }
}
