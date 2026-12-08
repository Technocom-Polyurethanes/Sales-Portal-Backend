namespace sales_portal.core.Chat;

/// <summary>
/// Where chat attachment bytes live. Keys are server generated ("yyyy/MM/&lt;guid&gt;"), so a
/// user supplied file name never reaches a path. A thumbnail lives at the same key + ".thumb".
/// </summary>
public interface IChatFileStore
{
    string RootPath { get; }

    long AvailableFreeBytes { get; }

    long TotalDiskBytes { get; }

    Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default);

    /// <summary>Null when the file is missing (purged or deleted outside the app).</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Deletes the file and its thumbnail; returns the bytes freed (0 when nothing existed).</summary>
    Task<long> DeleteAsync(string key, CancellationToken cancellationToken = default);

    long GetSize(string key);
}
