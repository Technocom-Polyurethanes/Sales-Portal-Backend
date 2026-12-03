namespace sales_portal.domain.Enums;

/// <summary>Stored as plain strings so the queue is readable with psql.</summary>
public static class JobStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string Retrying = "Retrying";
    public const string Interrupted = "Interrupted";

    public static readonly string[] All =
    [
        Queued, Running, Succeeded, Failed, Cancelled, Retrying, Interrupted
    ];

    public static bool IsTerminal(string status) =>
        status is Succeeded or Failed or Cancelled;

    public static bool CanClaim(string status) => status is Queued or Retrying;
}
