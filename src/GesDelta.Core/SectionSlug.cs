using System.Text.RegularExpressions;

namespace GesDelta.Core;

public static partial class SectionSlug
{
    public static string Create(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        var slug = title.ToLowerInvariant();

        slug = WhitespaceRegex().Replace(slug, "-");
        slug = InvalidCharactersRegex().Replace(slug, "");
        slug = RepeatedHyphensRegex().Replace(slug, "-");
        slug = slug.Trim('-');

        if (slug.Length == 0)
        {
            throw new ArgumentException(
                "Section title produces an empty slug.",
                nameof(title));
        }

        return slug;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"[^\p{L}\p{Nd}-]")]
    private static partial Regex InvalidCharactersRegex();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex RepeatedHyphensRegex();
}