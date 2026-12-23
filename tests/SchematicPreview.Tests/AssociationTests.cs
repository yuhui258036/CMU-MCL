// SPDX-License-Identifier: GPL-3.0-only
using CMUmcl.Content;
using Microsoft.Win32;

internal static partial class Program
{
    private static void AssociationTests()
    {
        // All paths below are relative to a disposable test key, never the real Classes tree.
        string testKey = @"Software\CMUmcl.AssociationTests-" + Guid.NewGuid().ToString("N");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(testKey);
            string? Read(string path, string name = "")
            {
                using var key = root.OpenSubKey(path);
                return key?.GetValue(name) as string;
            }

            const string extension = @"Software\Classes\.litematic";
            const string openWith = extension + @"\OpenWithProgids";
            const string registered = @"Software\RegisteredApplications";
            const string installed = @"Software\Classes\CMUmcl.Litematic\shell\open\command";
            const string portable = @"Software\Classes\CMUmcl.Portable.Litematic\shell\open\command";
            const string installedExe = @"C:\Program Files\CMUmcl\CMUmcl.exe";
            const string portableExe = @"D:\投影 预览\CMUmcl.exe";
            using (var key = root.CreateSubKey(extension)) key.SetValue("", "Other.Preview");
            using (var key = root.CreateSubKey(openWith)) key.SetValue("Other.Preview", "");
            using (var key = root.CreateSubKey(installed)) key.SetValue("", $"\"{installedExe}\" \"%1\"");

            SchematicFileAssociation.Register(root, installedExe);
            SchematicFileAssociation.Register(root, portableExe);
            SchematicFileAssociation.Register(root, portableExe);
            Check(Read(installed) == $"\"{installedExe}\" \"%1\"" && Read(portable) == $"\"{portableExe}\" \"%1\"",
                "installed and portable handlers keep separate quoted single-file commands");
            Check(Read(extension) == "Other.Preview" && Read(openWith, "Other.Preview") == "" &&
                  Read(openWith, "CMUmcl.Litematic") == "" && Read(openWith, "CMUmcl.Portable.Litematic") == "",
                "Open With registration preserves the existing default and other handlers");
            foreach (string app in new[] { "CMUmcl", "CMUmcl Portable" })
            {
                string? capabilities = Read(registered, app);
                Check(capabilities != null && Read(capabilities, "ApplicationName") == app &&
                      Read(capabilities + @"\FileAssociations", ".litematic") == app.Replace(' ', '.') + ".Litematic",
                    app + " is selectable in Windows Default Apps");
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(testKey, false); }
    }
}
