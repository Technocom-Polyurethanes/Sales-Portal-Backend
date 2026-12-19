using sales_portal.domain.Enums;

namespace sales_portal.domain.Models;

public class DocumentSequence
{
    public DocumentKind DocumentKind { get; set; }
    public int Year { get; set; }
    public int LastValue { get; set; }
}
