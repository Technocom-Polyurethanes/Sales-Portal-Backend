namespace sales_portal.core.Calculations;

/// <summary>
/// Offer validity is counted in working days: Friday and Saturday are skipped.
/// Keep in sync with the frontend (src/lib/calculations/validity.ts).
/// </summary>
public static class OfferValidity
{
    /// <summary>
    /// The last of the <paramref name="workingDays"/>, counted from the issue date itself
    /// (day 1 when it is a working day).
    /// </summary>
    public static DateOnly ExpiryDate(DateOnly issueDate, int workingDays)
    {
        if (workingDays <= 0)
            return issueDate;

        // Start the day before, so that the issue date is counted too.
        var expiry = issueDate.AddDays(-1);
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
