using sales_portal.domain.Enums;

namespace sales_portal.domain.Interfaces;

public interface IDocumentSequenceStore
{
    Task<int> AllocateAsync(DocumentKind kind, int year, int? floor, CancellationToken cancellationToken = default);
    Task<int> PeekAsync(DocumentKind kind, int year, CancellationToken cancellationToken = default);
    Task<bool> HasCounterAsync(DocumentKind kind, CancellationToken cancellationToken = default);
    Task SyncAsync(CancellationToken cancellationToken = default);
}
