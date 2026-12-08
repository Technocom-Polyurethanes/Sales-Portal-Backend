namespace sales_portal.core.Configuration;

/// <summary>
/// Chat file storage settings (section "Chat"). The folder must be outside the web root and the
/// publish folder; it is never served by static files. See <see cref="ResolvePath"/>.
/// </summary>
public class ChatStorageOptions
{
    public const string SectionName = "Chat";

    public string StoragePath { get; set; } = string.Empty;

    /// <summary>Uploads are refused when the disk is below this many bytes (default 2 GB).</summary>
    public long MinFreeDiskBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Makes a relative storage path absolute, for hosts that do not show the full server path.
    /// It never lands inside the app folder, where a deployment would delete the files: both
    /// "chat-storage" and "..\chat-storage" mean the folder beside the app. Absolute and empty
    /// values are returned unchanged.
    /// </summary>
    public static string ResolvePath(string path, string appFolder)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathFullyQualified(path)) return path;

        var relative = path.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar);
        var app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appFolder));
        var resolved = Path.GetFullPath(relative, app);
        var insideApp = resolved.Equals(app, StringComparison.OrdinalIgnoreCase)
            || resolved.StartsWith(app + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        return insideApp ? Path.GetFullPath(relative, Path.GetDirectoryName(app)!) : resolved;
    }
}
