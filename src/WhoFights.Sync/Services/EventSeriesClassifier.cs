namespace WhoFights.Sync.Services;

// Discovers a promotion's recurring sub-series (e.g. "Friday Fights" within
// ONE, "Fight Night" within UFC) directly from event titles, with no
// hardcoded list of known series names per promotion.
public static class EventSeriesClassifier
{
    public static string? ExtractSubSeries(string promotionCode, string title)
    {
        if (!StartsWithWholeWord(title, promotionCode))
            return null;

        var rest = title.AsSpan(promotionCode.Length).TrimStart();

        // Drop everything from the first colon onward (matchup/location descriptor).
        var colonIndex = rest.IndexOf(':');
        if (colonIndex >= 0)
            rest = rest[..colonIndex];

        rest = rest.Trim();

        // Truncate at the first digit ("Friday Fights 170" -> "Friday Fights",
        // "LANDMARK 16 in NAGASAKI" -> "LANDMARK", "331" -> null).
        var digitIndex = rest.IndexOfAnyInRange('0', '9');
        if (digitIndex >= 0)
            rest = rest[..digitIndex].TrimEnd();

        return rest.IsEmpty ? null : rest.ToString();
    }

    // Prevents "MVP" from matching inside "MVPW".
    private static bool StartsWithWholeWord(string title, string prefix) =>
        title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (title.Length == prefix.Length || char.IsWhiteSpace(title[prefix.Length]));
}
