using System.Globalization;

namespace StickFlash.Core;

/// <summary>
/// Path helpers. Catalog and stick paths always use forward slashes (as on the Mac) so stickflash.json
/// stays the same file on both systems; they're turned into Windows paths only when touching the disk.
/// </summary>
public static class Fs
{
    /// <summary>Joins a base folder and a relative path written with / or \.</summary>
    public static string Join(string baseDir, string relative)
    {
        var parts = relative.Split('/', '\\').Where(p => p.Length > 0 && p != ".");
        return Normalize(parts.Aggregate(baseDir, Path.Combine));
    }

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Keep roots whole: "C:\" and "/".
        return trimmed.Length == 0 || trimmed.EndsWith(':') ? full : trimmed;
    }

    /// <summary>Same file? Case-insensitive on Windows, where the file system is too.</summary>
    public static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Relative path from base to path with forward slashes, "." when equal (Mac: relative(_:to:)).</summary>
    public static string Relative(string path, string baseDir)
    {
        var b = Normalize(baseDir);
        var p = Normalize(path);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!p.StartsWith(b, cmp)) return p;
        var rest = p[b.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return rest.Length == 0 ? "." : rest.Replace('\\', '/');
    }

    /// <summary>Sort key matching the Mac's path order (forward slashes).</summary>
    public static string SortKey(string path) => path.Replace('\\', '/');

    /// <summary>Extension without the dot, like NSString.pathExtension: only / separates folders.</summary>
    public static string Extension(string name)
    {
        var slash = name.LastIndexOf('/');
        var last = slash >= 0 ? name[(slash + 1)..] : name;
        var dot = last.LastIndexOf('.');
        return dot > 0 && dot < last.Length - 1 ? last[(dot + 1)..] : "";
    }

    /// <summary>Last path component, splitting on / and \.</summary>
    public static string LastComponent(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var i = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        return i >= 0 ? trimmed[(i + 1)..] : trimmed;
    }

    public static bool IsHidden(FileSystemInfo info) =>
        info.Name.StartsWith('.') || (info.Attributes & FileAttributes.Hidden) != 0;

    /// <summary>Decimal byte counts like the Mac's ByteCountFormatter: "512 MB", "31.9 GB".</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 1000) return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = { "KB", "MB", "GB", "TB", "PB" };
        double v = bytes;
        var i = -1;
        while (v >= 1000 && i < units.Length - 1) { v /= 1000; i++; }
        var format = i <= 0 ? "0" : i == 1 ? "0.#" : "0.##";
        return $"{v.ToString(format, CultureInfo.InvariantCulture)} {units[i]}";
    }

    public static string HomeShortened(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }
}
