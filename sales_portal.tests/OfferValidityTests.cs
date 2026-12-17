using sales_portal.core.Calculations;
using Xunit;

namespace sales_portal.tests;

public class OfferValidityTests
{
    [Theory]
    [InlineData("2026-12-06", 1, "2026-12-06")] // the issue date is day 1
    [InlineData("2026-12-06", 4, "2026-12-09")] // Sunday to Wednesday
    [InlineData("2026-12-03", 7, "2026-12-13")]
    [InlineData("2026-12-10", 2, "2026-12-13")] // issued Thursday
    [InlineData("2026-12-11", 1, "2026-12-13")] // issued Friday
    [InlineData("2026-12-12", 1, "2026-12-13")] // issued Saturday
    [InlineData("2026-12-28", 7, "2027-01-05")] // crosses the year
    [InlineData("2026-12-03", 0, "2026-12-03")]
    public void Expiry_skips_Friday_and_Saturday(string issue, int days, string expected)
    {
        var expiry = OfferValidity.ExpiryDate(DateOnly.Parse(issue), days);

        Assert.Equal(DateOnly.Parse(expected), expiry);
    }
}
