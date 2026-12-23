// SPDX-License-Identifier: GPL-3.0-only
using System.Windows;
using CMUmcl.Content;

namespace CMUmcl;

internal static class LauncherFileDrop
{
    internal static string? SingleFile(IDataObject data, bool allowMrpack)
    {
        if (data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } files) return null;
        string path = files[0];
        if (string.IsNullOrEmpty(path)) return null;
        return SchematicFile.IsSupportedPath(path) || (allowMrpack && path.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            ? path : null;
    }

    internal static void Enable(Window window, Action<string>? importMrpack = null, Func<bool>? blocked = null)
    {
        bool opening = false;
        window.AllowDrop = true;
        window.PreviewDragEnter += Handle;
        window.PreviewDragOver += Handle;
        window.PreviewDrop += Handle;

        void Handle(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            if (opening || blocked?.Invoke() == true || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
            string? path = SingleFile(e.Data, importMrpack != null);
            if (path == null) return;
            e.Effects = DragDropEffects.Copy;
            if (e.RoutedEvent != DragDrop.PreviewDropEvent) return;
            opening = true;
            try
            {
                if (SchematicFile.IsSupportedPath(path))
                {
                    if (!SchematicPreviewWindow.Open(path)) e.Effects = DragDropEffects.None;
                }
                else importMrpack!(path);
            }
            finally { opening = false; }
        }
    }
}
