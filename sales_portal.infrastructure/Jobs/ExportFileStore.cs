using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;

namespace sales_portal.infrastructure.Jobs;

/// <summary>
/// The only place export CSV files are named, written, deleted or swept. Paths come from the
/// job id and the configured folder, never from user input or a stored job result.
/// </summary>
public sealed class ExportFileStore(
    IOptions<JobOptions> options,
    ILogger<ExportFileStore> logger)
{
    // The old handler wrote audit-export-{Guid}.csv straight into the OS temp folder.
    private static readonly Regex LegacyFileName =
        new(@"^audit-export-[0-9a-fA-F-]{32,36}\.csv$", RegexOptions.CultureInvariant);

    private readonly JobOptions _options = options.Value;

    public static string FileName(Guid jobId) => $"audit-export-{jobId:N}.csv";

    public string PathFor(Guid jobId) => Path.Combine(_options.ExportDirectory, FileName(jobId));

    /// <summary>A per-run temp name, so a recovered duplicate run cannot delete another run's file.</summary>
    public string NewTempPath(Guid jobId) => $"{PathFor(jobId)}.{Guid.NewGuid():N}.tmp";

    public void EnsureDirectory()
    {
        var directory = _options.ExportDirectory;
        System.IO.Directory.CreateDirectory(directory);
        if (OperatingSystem.IsWindows()) return;

        // /tmp is shared: never trust a pre-created directory or a symlink planted there.
        if (new DirectoryInfo(directory).LinkTarget is not null)
        {
            throw new InvalidOperationException("The export directory must not be a symbolic link.");
        }

        File.SetUnixFileMode(
            directory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Replaces the final file atomically, so a half-written CSV is never served.</summary>
    public void Commit(Guid jobId, string tempPath) =>
        File.Move(tempPath, PathFor(jobId), overwrite: true);

    public void Delete(Guid jobId)
    {
        try
        {
            File.Delete(PathFor(jobId));
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not delete the export file of job {JobId}.", jobId);
        }
    }

    /// <summary>
    /// Deletes expired files in the export folder. Only this app's export names are touched,
    /// so a misconfigured folder can never wipe unrelated files.
    /// </summary>
    public int SweepExpired(DateTimeOffset now) =>
        Sweep(_options.ExportDirectory, now, name => name.StartsWith("audit-export-", StringComparison.Ordinal));

    /// <summary>
    /// Deletes old files left in <paramref name="directory"/> (the OS temp folder by default)
    /// by the pre-folder handler. Only exact legacy names are touched.
    /// </summary>
    public int SweepLegacy(DateTimeOffset now, string? directory = null) =>
        Sweep(directory ?? Path.GetTempPath(), now, LegacyFileName.IsMatch);

    private int Sweep(string directory, DateTimeOffset now, Func<string, bool> matches)
    {
        if (!System.IO.Directory.Exists(directory)) return 0;

        var cutoff = now.AddHours(-Math.Max(1, _options.ExportFileRetentionHours)).UtcDateTime;
        var deleted = 0;

        foreach (var file in System.IO.Directory.EnumerateFiles(directory))
        {
            try
            {
                if (!matches(Path.GetFileName(file))) continue;
                if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;

                File.Delete(file);
                deleted++;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not delete the old export file {File}.", file);
            }
        }

        return deleted;
    }
}
