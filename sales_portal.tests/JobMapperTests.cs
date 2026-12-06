using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using Xunit;

namespace SalesPortal.Tests;

public class JobMapperTests
{
    [Fact]
    public void Result_keeps_every_other_field()
    {
        var job = new BackgroundJob
        {
            Type = "import.commit",
            Status = JobStatuses.Succeeded,
            Result = """{"imported":3,"errors":[{"row":1,"message":"bad"}],"ok":true}"""
        };

        var result = JobMapper.ToDto(job).Result!.Value;

        Assert.Equal(3, result.GetProperty("imported").GetInt32());
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal("bad", result.GetProperty("errors")[0].GetProperty("message").GetString());
    }

    [Fact]
    public void Result_drops_a_legacy_file_path()
    {
        var job = new BackgroundJob
        {
            Type = "audit.export",
            Status = JobStatuses.Succeeded,
            Result = """{"filePath":"/tmp/audit-export-x.csv","fileName":"x.csv","rowCount":2}"""
        };

        var result = JobMapper.ToDto(job).Result!.Value;

        Assert.False(result.TryGetProperty("filePath", out _));
        Assert.Equal(2, result.GetProperty("rowCount").GetInt32());
    }
}
