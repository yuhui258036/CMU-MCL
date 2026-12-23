// SPDX-License-Identifier: GPL-3.0-only
using System.IO;

namespace CMUmcl.Content;

internal static class SchematicFile
{
    internal const long SizeLimit = 64L * 1024 * 1024;

    // Shell activation and drag-over use the same inexpensive check. Never probe a
    // UNC/device path or alternate data stream supplied by another process.
    internal static bool IsSupportedPath(string? path) =>
        path != null && path.Length >= 4 && char.IsLetter(path[0]) && path[1] == ':' &&
        (path[2] == '\\' || path[2] == '/') && path.IndexOf(':', 2) < 0 &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0 && path.IndexOfAny(['*', '?']) < 0 &&
        path.EndsWith(".litematic", StringComparison.OrdinalIgnoreCase);

    internal static string Validate(string path)
    {
        if (!IsSupportedPath(path)) throw new IOException("请选择本机的 .litematic 投影文件。");
        string full = Path.GetFullPath(path);
        SchematicPreviewSession.CheckRegularPath(full);
        var file = new FileInfo(full);
        if (!file.Exists) throw new IOException("找不到投影文件，或文件不可读。");
        if (file.Length is 0 or > SizeLimit) throw new IOException("投影文件为空或超过 64 MiB。");
        return full;
    }
}
