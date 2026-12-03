namespace sales_portal.domain.Jobs;

/// <summary>Stable, sanitised codes the frontend can translate.</summary>
public static class JobErrorCodes
{
    public const string Interrupted = "interrupted";
    public const string TransientDatabase = "transient_database";
    public const string HandlerFailed = "handler_failed";
    public const string Validation = "validation";
    public const string QueueFull = "queue_full";
    public const string PayloadTooLarge = "payload_too_large";
    public const string Forbidden = "forbidden";
    public const string ImportConflict = "import_conflict";
    public const string Cancelled = "cancelled";
    public const string NotFound = "not_found";

    public static bool IsRetryable(string? code) =>
        code is not (Validation or PayloadTooLarge or Forbidden or ImportConflict or Cancelled or NotFound);
}
