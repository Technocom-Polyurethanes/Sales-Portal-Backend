namespace sales_portal.core.DTOs;

/// <summary>The small, durable reference stored on an import-commit job.</summary>
public class ImportCommitJobPayload
{
    public Guid ImportId { get; set; }
}
