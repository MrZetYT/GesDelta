namespace GesDelta.Storage;

// SQL values, never SQL syntax. websearch_to_tsquery is intentionally used
// instead of to_tsquery so punctuation is accepted without syntax errors.
public sealed record QaSearchTerms(string TsQuery, string[] Patterns)
{
    public static QaSearchTerms Build(IReadOnlyList<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (terms.Count > 5 || terms.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 60 || t.Contains('\0')))
            throw new ArgumentException("Invalid QA search terms.", nameof(terms));

        // Do not let quotes in a term escape the quoted websearch phrase.
        // Punctuation has no literal significance in the simple FTS dictionary.
        var tsQuery = string.Join(" or ", terms.Select(t =>
            "\"" + t.Replace('"', ' ') + "\""));
        var patterns = terms.Select(t => "%" + t
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%").ToArray();
        return new QaSearchTerms(tsQuery, patterns);
    }
}
