using System.Text.Json.Serialization;

namespace sales_portal.core.DTOs;

/// <summary>Payload for an audit export job.</summary>
public class AuditExportJobPayload
{
    [JsonPropertyName("from")]
    public DateTimeOffset? From { get; set; }

    [JsonPropertyName("to")]
    public DateTimeOffset? To { get; set; }

    [JsonPropertyName("actorId")]
    public Guid? ActorId { get; set; }

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("action")]
    public string? Action { get; set; }

    [JsonPropertyName("entityType")]
    public string? EntityType { get; set; }

    [JsonPropertyName("outcome")]
    public string? Outcome { get; set; }

    [JsonPropertyName("search")]
    public string? Search { get; set; }
}