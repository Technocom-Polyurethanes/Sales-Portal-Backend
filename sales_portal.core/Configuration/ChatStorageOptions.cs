namespace sales_portal.core.Configuration;

/// <summary>
/// Chat file storage settings (section "Chat"). The folder must be an absolute path outside the
/// web root and the publish folder; it is never served by static files.
/// </summary>
public class ChatStorageOptions
{
    public const string SectionName = "Chat";

    public string StoragePath { get; set; } = string.Empty;

    /// <summary>Uploads are refused when the disk is below this many bytes (default 2 GB).</summary>
    public long MinFreeDiskBytes { get; set; } = 2L * 1024 * 1024 * 1024;
}
