using sales_portal.domain.Enums;

namespace sales_portal.core.DTOs;

public class UpdateOfferStatusDto
{
    public OfferStatus Status { get; set; }
    public bool Override { get; set; }
    public string? OverrideReason { get; set; }
}
