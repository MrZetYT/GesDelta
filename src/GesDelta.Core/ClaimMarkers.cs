using System.Globalization;
using System.Text.RegularExpressions;

namespace GesDelta.Core;

public static partial class ClaimMarkers
{
    public static string Format(long claimId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            claimId);

        return "[c:" +
               claimId.ToString(CultureInfo.InvariantCulture) +
               "]";
    }

    public static IReadOnlyList<long> ExtractIds(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var ids = new List<long>();

        foreach (Match match in StoredMarkerRegex().Matches(text))
        {
            if (!long.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var id) ||
                id <= 0)
            {
                throw new FormatException(
                    $"Invalid Claim marker: {match.Value}");
            }

            ids.Add(id);
        }

        return ids;
    }

    public static bool ContainsStoredMarker(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return StoredMarkerRegex().IsMatch(text);
    }

    [GeneratedRegex(@"\[c:(\d+)\]")]
    private static partial Regex StoredMarkerRegex();
    
    public static string ReplaceLocalMarkers(
        string text,
        IReadOnlyDictionary<string, long> claimIds)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(claimIds);

        return LocalMarkerRegex().Replace(text, match =>
        {
            var reference = match.Groups[1].Value;

            if (!claimIds.TryGetValue(reference, out var id))
            {
                throw new InvalidOperationException(
                    $"Unknown local Claim reference: {reference}");
            }

            return Format(id);
        });
    }

    public static bool ContainsLocalMarker(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return LocalMarkerRegex().IsMatch(text);
    }

    [GeneratedRegex(@"\[\[(c[1-9][0-9]*)\]\]")]
    private static partial Regex LocalMarkerRegex();
}