namespace sales_portal.core.Configuration;

public class JobOptions
{
    public const string SectionName = "Jobs";

    public int MaxConcurrent { get; set; } = 1;
    public int LeaseSeconds { get; set; } = 60;
    public int HeartbeatSeconds { get; set; } = 15;
    public int RecoveryIntervalSeconds { get; set; } = 30;
    public int IdlePollSeconds { get; set; } = 2;
    public int MaxIdlePollSeconds { get; set; } = 30;
    public int MaxAttempts { get; set; } = 3;
    public int MaxRowsPerChunk { get; set; } = 200;
    public long MaxUploadBytes { get; set; } = 5 * 1024 * 1024;
    public int MaxQueueDepthPerUser { get; set; } = 20;
    public int RetentionDays { get; set; } = 30;
    public string ExportDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "sales-portal-exports");
    public int ExportFileRetentionHours { get; set; } = 24;
    public bool QueueImportCommit { get; set; }
}
