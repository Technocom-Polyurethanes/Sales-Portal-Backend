using Microsoft.Extensions.Logging.Abstractions;
using sales_portal.core.Configuration;
using sales_portal.infrastructure.Jobs;
using Xunit;

namespace SalesPortal.Tests;

public class ExportFileStoreTests
{
    [Fact]
    public void SweepExpired_deletes_only_old_files_in_the_export_folder()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        Directory.CreateDirectory(exports);
        var old = Write(exports, "audit-export-old.csv", DateTime.UtcNow.AddHours(-25));
        var fresh = Write(exports, "audit-export-fresh.csv", DateTime.UtcNow.AddHours(-1));
        var unrelated = Write(exports, "notes.txt", DateTime.UtcNow.AddHours(-25));
        var outside = Write(temp.Path, "outside.csv", DateTime.UtcNow.AddHours(-25));

        var deleted = Store(exports).SweepExpired(DateTimeOffset.UtcNow);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void SweepLegacy_deletes_only_old_matching_files_in_the_given_directory()
    {
        using var temp = new TempDirectory();
        var oldLong = Write(temp.Path, $"audit-export-{Guid.NewGuid()}.csv", DateTime.UtcNow.AddHours(-25));
        var oldShort = Write(temp.Path, $"audit-export-{Guid.NewGuid():N}.csv", DateTime.UtcNow.AddHours(-25));
        var fresh = Write(temp.Path, $"audit-export-{Guid.NewGuid()}.csv", DateTime.UtcNow.AddHours(-1));
        var otherName = Write(temp.Path, "audit-export-not-a-guid.csv", DateTime.UtcNow.AddHours(-25));
        var otherPrefix = Write(temp.Path, $"backup-{Guid.NewGuid()}.csv", DateTime.UtcNow.AddHours(-25));
        var directory = Path.Combine(temp.Path, $"audit-export-{Guid.NewGuid()}.csv");
        Directory.CreateDirectory(directory);

        var deleted = Store(temp.Path).SweepLegacy(DateTimeOffset.UtcNow, temp.Path);

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(oldLong));
        Assert.False(File.Exists(oldShort));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(otherName));
        Assert.True(File.Exists(otherPrefix));
        Assert.True(Directory.Exists(directory));
    }

    private static string Write(string directory, string name, DateTime lastWriteUtc)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "data");
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    private static ExportFileStore Store(string directory) =>
        new(
            Microsoft.Extensions.Options.Options.Create(new JobOptions { ExportDirectory = directory }),
            NullLogger<ExportFileStore>.Instance);
}
