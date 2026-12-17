namespace sales_portal.core.Calculations;

/// <summary>
/// Offer validity is counted in working days: Friday and Saturday are skipped.
/// Keep in sync with the frontend (src/lib/calculations/validity.ts).
/// </summary>
public static class OfferValidity
{
    /// <summary>The last of the <paramref name="workingDays"/> that follow the issue date.</summary>
    public static DateOnly ExpiryDate(DateOnly issueDate, int workingDays)
    {
        var expiry = issueDate;
        var remaining = workingDays;
        while (remaining > 0)
        {
            expiry = expiry.AddDays(1);
            if (expiry.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday))
                remaining--;
        }

        return expiry;
    }
}
