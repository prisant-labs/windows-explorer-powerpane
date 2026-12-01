using System;
using System.IO;
using System.Windows;

namespace PowerPane.UI
{
    /// <summary>Where on a folder row a file drag from Explorer is (#329).</summary>
    internal enum RowDropZone { Before, Into, After }

    /// <summary>What a folder row does with a file drag from Explorer (#328).</summary>
    internal enum RowDropAction
    {
        /// <summary>The row leaves the event to the group around it, which pins at its line.</summary>
        PassThrough,
        /// <summary>The row shows the no-drop cursor and ignores the drop.</summary>
        Refuse,
        /// <summary>The row puts the dropped items into its folder on disk.</summary>
        Into
    }

    /// <summary>The decisions behind a file drag from Explorer over the pane, kept apart from the
    /// controls so they can be tested. Nothing here touches the disk: a drag event arrives many times
    /// a second on the thread Explorer shares input with.</summary>
    internal static class DropIntent
    {
        /// <summary>The share of a split row's height, at its top and at its bottom, that passes the
        /// drop to the group's line, so a pin can still be added beside a folder.</summary>
        internal const double EdgeShare = 0.25;

        /// <summary>Which part of a row the pointer is over. Only a split row has edges: a pinned
        /// folder in a group, which has a line to pass to. Every other row is all Into.</summary>
        internal static RowDropZone RowZone(double y, double height, bool splitRow)
        {
            if (!splitRow || height <= 0) return RowDropZone.Into;
            if (y < height * EdgeShare) return RowDropZone.Before;
            if (y > height * (1 - EdgeShare)) return RowDropZone.After;
            return RowDropZone.Into;
        }

        /// <summary>What a folder row does with a file drag. While dropping onto folders is off, a
        /// row inside a group passes the drag to the group, which pins, and any other row refuses it,
        /// because there is nothing else it could mean there. While it is on, the edges of a split
        /// row pass, and the rest of the row takes the drop.</summary>
        internal static RowDropAction RowAction(bool dropIntoFolders, bool inGroup, RowDropZone zone)
        {
            if (!dropIntoFolders) return inGroup ? RowDropAction.PassThrough : RowDropAction.Refuse;
            return zone == RowDropZone.Into ? RowDropAction.Into : RowDropAction.PassThrough;
        }

        /// <summary>The label on a row that will take the drop. It names the folder and what will
        /// happen to the files, in Explorer's words; with the menu to come, it names both choices.</summary>
        internal static string IntoLabel(bool ask, DragDropEffects effect, string folderPath)
        {
            string leaf = FolderLeaf(folderPath);
            if (ask) return "Move or copy into " + leaf + "\u2026";
            if ((effect & DragDropEffects.Link) != 0 && (effect & (DragDropEffects.Move | DragDropEffects.Copy)) == 0)
                return "Create shortcut in " + leaf;
            if ((effect & DragDropEffects.Move) != 0) return "Move into " + leaf;
            return "Copy into " + leaf;
        }

        /// <summary>The label on a line or an outlined group: the drop adds a pin to that group.</summary>
        internal static string AddLabel(string groupName)
        {
            return "Add to " + (string.IsNullOrWhiteSpace(groupName) ? "this group" : groupName.Trim());
        }

        /// <summary>A folder's own name for a label or a menu, or the whole path for a drive root
        /// such as <c>D:\</c>, which has no name of its own.</summary>
        internal static string FolderLeaf(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string leaf;
            try { leaf = Path.GetFileName(path.TrimEnd('\\', '/')); }
            catch (ArgumentException) { leaf = null; }
            return string.IsNullOrEmpty(leaf) ? path : leaf;
        }

        /// <summary>The menu entry shown in bold: the one the drop would have done without the menu,
        /// which is the effect File Explorer's rules chose from the drive and the modifier keys.</summary>
        internal static DragDropEffects MenuDefault(DragDropEffects effect)
        {
            if ((effect & DragDropEffects.Move) != 0) return DragDropEffects.Move;
            if ((effect & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
            if ((effect & DragDropEffects.Link) != 0) return DragDropEffects.Link;
            return DragDropEffects.None;
        }
    }
}
