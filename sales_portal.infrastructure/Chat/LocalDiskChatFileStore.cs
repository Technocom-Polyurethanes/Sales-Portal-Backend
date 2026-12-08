using Microsoft.Extensions.Options;
using sales_portal.core.Chat;
using sales_portal.core.Configuration;

namespace sales_portal.infrastructure.Chat;

/// <summary>
/// Local disk storage for chat attachments. It fails at startup when the configured folder is
/// missing or not writable, and refuses keys that would escape the root.
/// </summary>
public sealed class LocalDiskChatFileStore : IChatFileStore
{
    private readonly string _root;
    private readonly string _rootWithSeparator;

    public LocalDiskChatFileStore(IOptions<ChatStorageOptions> optionsAccessor)
    {
        var options = optionsAccessor.Value;
        if (string.IsNullOrWhiteSpace(options.StoragePath) || !Path.IsPathFullyQualified(options.StoragePath))
        {
            throw new InvalidOperationException(
                "Chat:StoragePath must be configured with an absolute folder path outside the web root.");
        }

        _root = Path.GetFullPath(options.StoragePath);
        _rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;

        try
        {
            Directory.CreateDirectory(_root);
            var probe = Path.Combine(_root, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Chat:StoragePath '{_root}' is not writable: {exception.Message}", exception);
        }
    }

    public string RootPath => _root;

    public long AvailableFreeBytes
    {
        get
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace;
            }
            catch (IOException)
            {
                // Unknown free space fails closed: refusing uploads beats filling the disk.
                return 0;
            }
            catch (ArgumentException)
            {
                return 0;
            }
        }
    }

    public long TotalDiskBytes
    {
        get
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(_root)!).TotalSize;
            }
            catch (IOException)
            {
                return 0;
            }
            catch (ArgumentException)
            {
                return 0;
            }
        }
    }

    public async Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporary = path + ".tmp";
        try
        {
            await using (var file = new FileStream(
                temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            // Atomic move: a crash never leaves a half written attachment under its final key.
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = Resolve(key);
        if (!File.Exists(path)) return Task.FromResult<Stream?>(null);

        Stream stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public Task<long> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = Resolve(key);
        long freed = 0;
        foreach (var candidate in new[] { path, path + ".thumb" })
        {
            if (!File.Exists(candidate)) continue;
            // A locked file throws: the purge job fails and retries instead of losing the bytes.
            freed += new FileInfo(candidate).Length;
            File.Delete(candidate);
        }

        return Task.FromResult(freed);
    }

    public long GetSize(string key)
    {
        var path = Resolve(key);
        long size = 0;
        foreach (var candidate in new[] { path, path + ".thumb" })
        {
            if (File.Exists(candidate)) size += new FileInfo(candidate).Length;
        }

        return size;
    }

    private string Resolve(string key)
    {
        // Both slashes are separators: Linux would otherwise read a backslash as part of a file name.
        var relative = key.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        if (!path.StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The storage key escapes the chat storage root.");
        }

        return path;
    }
}
