using sales_portal.domain.Enums;

namespace sales_portal.domain.Interfaces;

public interface IDocumentSequenceReleaser
{
    Task ReleaseAsync(DocumentKind kind, int year, int number, CancellationToken cancellationToken = default);
}
