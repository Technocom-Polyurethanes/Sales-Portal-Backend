namespace sales_portal.core.DTOs;

public class OfferDraftLineDto
{
    public Guid Id { get; set; }
    public int SortOrder { get; set; }
    public Guid MaterialId { get; set; }
    // Read-populated from the live material catalog; ignored by OfferCalculator on write.
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public string? Category { get; set; }
    // Name kept for compatibility: the rate is per the line's selected UOM.
    public decimal RatePerKg { get; set; }
    public string Uom { get; set; } = "kg";
    public decimal Quantity { get; set; }
    public decimal QuantityKg { get; set; }
    public decimal Amount { get; set; }
    public decimal DiscountPercent { get; set; }
    public bool ShowSpecifications { get; set; }
    public string? CustomSpecifications { get; set; }
    public List<OfferDraftPackagingDto> Packaging { get; set; } = new();
}
