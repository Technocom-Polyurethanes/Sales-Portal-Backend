namespace sales_portal.domain.Jobs;

/// <summary>Stable job type names shared by the queue, handlers and API.</summary>
public static class JobTypes
{
    public const string ImportCommit = "import.commit";
    public const string AuditExport = "audit.export";
}
