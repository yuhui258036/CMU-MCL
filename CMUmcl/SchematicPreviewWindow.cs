// SPDX-License-Identifier: GPL-3.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CMUmcl.Content;

namespace CMUmcl;

// A single modeless viewer keeps a drop from navigating away from an active
// install, editor, or login. It also runs on its own for Explorer activation.
internal sealed class SchematicPreviewWindow : Window
{
    private SchematicPreviewWindow()
    {
        Width = 1100;
        Height = 760;
        MinWidth = 540;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        if (TryFindResource(typeof(Button)) is Style style) Resources["SecondaryButton"] = style;
        Appearance.AppearanceManager.TrackWindow(this);
        LauncherFileDrop.Enable(this);
        Closed += (_, _) => (Content as InstanceContentView)?.Close();
    }

    internal static bool Open(string path)
    {
        try { path = SchematicFile.Validate(path); }
        catch (Exception ex)
        {
            LauncherPrompt.ShowForApp(ex.Message, "无法预览投影", image: MessageBoxImage.Warning);
            return false;
        }

        var window = Application.Current.Windows.OfType<SchematicPreviewWindow>().FirstOrDefault()
            ?? new SchematicPreviewWindow();
        var view = new InstanceContentView(path, window.Confirm)
        {
            Margin = new Thickness(18, 14, 18, 12)
        };
        view.BackRequested += window.Close;
        (window.Content as InstanceContentView)?.Close();
        window.Title = Path.GetFileName(path) + " — CMUmcl 投影预览";
        window.Content = view;
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        view.OpenSchematicPreview(path);
        return true;
    }

    private Task<bool> Confirm(string title, string message) =>
        Task.FromResult(LauncherPrompt.Show(this, message, title, MessageBoxButton.YesNo) == MessageBoxResult.Yes);
}
