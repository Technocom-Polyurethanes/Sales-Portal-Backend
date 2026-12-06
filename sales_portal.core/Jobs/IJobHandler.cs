using sales_portal.domain.Models;

namespace sales_portal.core.Jobs;

/// <summary>One executable job type. Implementations must be safe to re-run after a crash.</summary>
public interface IJobHandler
{
    string Type { get; }

    /// <summary>Runs the job and returns the result the caller will see (or null).</summary>
    Task<object?> ExecuteAsync(
        BackgroundJob job,
        IJobProgress progress,
        CancellationToken cancellationToken);
}

/// <summary>Heartbeat and progress writes made while a job runs.</summary>
public interface IJobProgress
{
    Task ReportAsync(
        int percent,
        string? message,
        CancellationToken cancellationToken = default);
}

/// <summary>Resolves the handler for a stored job type.</summary>
public sealed class JobHandlerRegistry
{
    private readonly IReadOnlyDictionary<string, IJobHandler> _handlers;

    public JobHandlerRegistry(IEnumerable<IJobHandler> handlers) =>
        _handlers = handlers.ToDictionary(handler => handler.Type, StringComparer.Ordinal);

    public IJobHandler? Resolve(string type) =>
        _handlers.TryGetValue(type, out var handler) ? handler : null;
}
