using sales_portal.domain.Enums;

namespace sales_portal.domain.Jobs;

/// <summary>
/// The only allowed job transitions. A rejected transition means a race or a bug, so it throws
/// instead of silently overwriting a terminal job.
/// </summary>
public static class JobState
{
    private static readonly IReadOnlyDictionary<string, string[]> Allowed =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [JobStatuses.Queued] = [JobStatuses.Running, JobStatuses.Cancelled],
            [JobStatuses.Retrying] = [JobStatuses.Running, JobStatuses.Cancelled],
            [JobStatuses.Running] =
            [
                JobStatuses.Succeeded, JobStatuses.Failed, JobStatuses.Cancelled,
                JobStatuses.Interrupted, JobStatuses.Retrying
            ],
            [JobStatuses.Interrupted] = [JobStatuses.Retrying, JobStatuses.Failed],
            [JobStatuses.Failed] = [JobStatuses.Queued],
            [JobStatuses.Succeeded] = [],
            [JobStatuses.Cancelled] = []
        };

    public static bool CanTransition(string from, string to) =>
        Allowed.TryGetValue(from, out var next) && next.Contains(to, StringComparer.Ordinal);

    public static void EnsureTransition(string from, string to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidOperationException($"A job cannot move from {from} to {to}.");
        }
    }
}
