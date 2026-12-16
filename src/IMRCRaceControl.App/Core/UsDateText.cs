using System.Globalization;

namespace IMRCRaceControl.Core;

/// <summary>Calendar dates, independent of the Windows regional format.</summary>
public static class UsDateText
{
    public const string FormatPattern = "MM/dd/yyyy";
    public static string Format(DateTime? date) =>
        date?.ToString(FormatPattern, CultureInfo.InvariantCulture) ?? string.Empty;

    // Blank is an unbounded date filter. Required fields reject null separately.
    public static bool TryParse(string? text, out DateTime? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateTime.TryParseExact(text.Trim(), new[] { "M/d/yyyy", "MM/dd/yyyy" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        date = parsed.Date;
        return true;
    }
}
