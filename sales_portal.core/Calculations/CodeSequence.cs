using System.Globalization;

namespace sales_portal.core.Calculations;

public static class CodeSequence
{
    public const int First = 100001;

    /// <summary>
    /// The next numeric code: the highest existing numeric code plus one, or
    /// <see cref="First"/> when there is none. Non-numeric codes are ignored.
    /// </summary>
    public static int Next(IEnumerable<string?> codes)
    {
        int? highest = null;

        foreach (var code in codes)
        {
            if (!int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                continue;

            if (highest is null || value > highest)
                highest = value;
        }

        return highest is null ? First : highest.Value + 1;
    }
}
