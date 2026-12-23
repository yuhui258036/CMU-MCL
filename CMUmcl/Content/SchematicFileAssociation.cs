// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CMUmcl.Content;

internal static class SchematicFileAssociation
{
    private static string Executable => typeof(SchematicFileAssociation).Assembly.Location;
    private static string Command(string executable) => $"\"{executable}\" \"%1\"";

    // A portable copy must not redirect a choice made for the installed copy,
    // and uninstalling the latter must leave the portable handler intact.
    private static (string Id, string Name) Identity(RegistryKey root, string executable)
    {
        using var installed = root.OpenSubKey(@"Software\Classes\CMUmcl.Litematic\shell\open\command");
        return string.Equals(installed?.GetValue("") as string, Command(executable), StringComparison.OrdinalIgnoreCase)
            ? ("CMUmcl", "CMUmcl") : ("CMUmcl.Portable", "CMUmcl Portable");
    }

    internal static void Register()
    {
        Register(Registry.CurrentUser, Executable);
        const uint SHCNE_ASSOCCHANGED = 0x08000000;
        SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
    }

    internal static void Register(RegistryKey root, string executable)
    {
        var (app, name) = Identity(root, executable);
        string progId = app + ".Litematic";
        string handler = @"Software\Classes\" + progId;
        string capabilities = $@"Software\{app}\Capabilities";
        string icon = $"\"{executable}\",0";

        void Set(string path, string key, string value)
        {
            using var subkey = root.CreateSubKey(path);
            subkey.SetValue(key, value, RegistryValueKind.String);
        }

        // Advertise the handler in Open With and Default Apps. Windows owns the user's choice.
        Set(handler, "", "Litematica Schematic");
        Set(handler + @"\Application", "ApplicationName", name);
        Set(handler + @"\DefaultIcon", "", icon);
        Set(handler + @"\shell\open\command", "", Command(executable));
        Set(@"Software\Classes\.litematic\OpenWithProgids", progId, "");
        Set(capabilities, "ApplicationName", name);
        Set(capabilities, "ApplicationDescription", "Preview Litematica schematics in CMUmcl");
        Set(capabilities, "ApplicationIcon", icon);
        Set(capabilities + @"\FileAssociations", ".litematic", progId);
        Set(@"Software\RegisteredApplications", name, capabilities);
    }

    internal static void OpenDefaultApps()
    {
        string uri = "ms-settings:defaultapps";
        if (Environment.OSVersion.Version.Build >= 22000)
            uri += "?registeredAppUser=" + Uri.EscapeDataString(Identity(Registry.CurrentUser, Executable).Name);
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
