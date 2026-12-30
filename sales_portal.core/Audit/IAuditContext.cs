namespace sales_portal.core.Audit;

public sealed record AdditionalAuditAction(
    string Action,
    string? Description = null,
    IReadOnlyDictionary<string, string>? Details = null);

/// <summary>Per-request enrichment filled by services next to the code that emits notifications.</summary>
public interface IAuditContext
{
    string? EntityType { get; }
    Guid? EntityId { get; }
    string? EntityLabel { get; }
    string? Description { get; }
    string? ActionOverride { get; }
    IReadOnlyDictionary<string, string> Details { get; }
    IReadOnlyList<AdditionalAuditAction> AdditionalActions { get; }

    void SetEntity(string type, Guid? id, string? label);

    void SetDescription(string description);

    void SetAction(string action);

    void AddDetail(string key, string value);

    void AddAdditionalAction(
        string action,
        string? description = null,
        IReadOnlyDictionary<string, string>? details = null);
}

public sealed class AuditContext : IAuditContext
{
    private readonly Dictionary<string, string> _details = new(StringComparer.Ordinal);
    private readonly List<AdditionalAuditAction> _additionalActions = [];

    public string? EntityType { get; private set; }
    public Guid? EntityId { get; private set; }
    public string? EntityLabel { get; private set; }
    public string? Description { get; private set; }
    public string? ActionOverride { get; private set; }
    public IReadOnlyDictionary<string, string> Details => _details;
    public IReadOnlyList<AdditionalAuditAction> AdditionalActions => _additionalActions;

    public void SetEntity(string type, Guid? id, string? label)
    {
        EntityType = type;
        EntityId = id;
        EntityLabel = label;
    }

    public void SetDescription(string description) => Description = description;

    public void SetAction(string action) => ActionOverride = action;

    public void AddDetail(string key, string value) => _details[key] = value;

    public void AddAdditionalAction(
        string action,
        string? description = null,
        IReadOnlyDictionary<string, string>? details = null)
        => _additionalActions.Add(new AdditionalAuditAction(action, description, details));
}

/// <summary>Used when a service is constructed outside an HTTP request (tests, jobs).</summary>
public sealed class NoAuditContext : IAuditContext
{
    public static readonly NoAuditContext Instance = new();

    private NoAuditContext() { }

    public string? EntityType => null;
    public Guid? EntityId => null;
    public string? EntityLabel => null;
    public string? Description => null;
    public string? ActionOverride => null;
    public IReadOnlyDictionary<string, string> Details => new Dictionary<string, string>();
    public IReadOnlyList<AdditionalAuditAction> AdditionalActions => [];

    public void SetEntity(string type, Guid? id, string? label) { }
    public void SetDescription(string description) { }
    public void SetAction(string action) { }
    public void AddDetail(string key, string value) { }
    public void AddAdditionalAction(string action, string? description = null, IReadOnlyDictionary<string, string>? details = null) { }
}
