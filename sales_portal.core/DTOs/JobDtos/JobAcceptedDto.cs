namespace sales_portal.core.DTOs;

/// <summary>A queued job, returned by the endpoint that created it.</summary>
public class JobAcceptedDto
{
    public Guid JobId { get; set; }
    public string Status { get; set; } = string.Empty;
    public string StatusUrl { get; set; } = string.Empty;
}
