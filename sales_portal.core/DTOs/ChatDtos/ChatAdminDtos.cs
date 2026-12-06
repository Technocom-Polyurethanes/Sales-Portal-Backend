namespace sales_portal.core.DTOs;

public class UsageDto
{
    public int Files { get; set; }
    public long Bytes { get; set; }
}

public class AgeBucketDto
{
    public string Label { get; set; } = string.Empty;
    public int Files { get; set; }
    public long Bytes { get; set; }
}

public class KindUsageDto
{
    public UsageDto Image { get; set; } = new();
    public UsageDto Document { get; set; } = new();
}

public class ChatStorageStatsDto
{
    public int TotalFiles { get; set; }
    public long TotalBytes { get; set; }
    public long DiskFreeBytes { get; set; }
    public long DiskTotalBytes { get; set; }
    public List<AgeBucketDto> ByAge { get; set; } = new();
    public KindUsageDto ByKind { get; set; } = new();
}

public class ChatPurgeCriteriaDto
{
    public int OlderThanDays { get; set; }
    public List<string>? Kinds { get; set; }
    public long? MinSizeBytes { get; set; }
    public List<string>? Scopes { get; set; }
}

public class ChatPurgeRequestDto : ChatPurgeCriteriaDto
{
    public bool Confirm { get; set; }
}

public class ChatPurgePreviewDto
{
    public int Files { get; set; }
    public long Bytes { get; set; }
}

public class ChatPurgeJobDto
{
    public Guid JobId { get; set; }
    public string Status { get; set; } = "queued";
    public int FilesTotal { get; set; }
    public int FilesDone { get; set; }
    public long BytesFreed { get; set; }
    public string? Error { get; set; }
}
