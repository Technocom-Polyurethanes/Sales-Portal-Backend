namespace sales_portal.core.Calculations;

public static class OfferUnitOfMeasure
{
    public const string Kg = "kg";
    public const string Ton = "ton";
    public const string Unit = "unit";

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? Kg : value.Trim().ToLowerInvariant();

    public static bool IsAllowed(string value) => value is Kg or Ton or Unit;

    // QuantityKg stays the weight for delivery and packaging text; only billing changes.
    public static decimal BilledQuantity(decimal quantityKg, int packages, string uom)
        => uom switch
        {
            Ton => MoneyMath.Round3(quantityKg / 1000m),
            Unit => packages,
            _ => quantityKg
        };
}
