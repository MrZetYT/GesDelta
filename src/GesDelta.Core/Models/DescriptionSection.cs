namespace GesDelta.Core.Models;

public sealed record DescriptionSection
{
    public string SectionId { get; }

    public string Title { get; }

    public string Text { get; }

    public DescriptionSection(string title, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        Title = ValidateTitle(title);
        SectionId = SectionSlug.Create(Title);
        Text = NormalizeText(text);
    }

    private static string ValidateTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        if (title.Contains('#') ||
            title.Contains('\r') ||
            title.Contains('\n'))
        {
            throw new ArgumentException(
                "Invalid section title.", nameof(title));
        }

        return title.Trim();
    }

    private static string NormalizeText(string text)
    {
        var lines = text
            .ReplaceLineEndings("\n")
            .Split('\n');

        var start = 0;
        var end = lines.Length;

        while (start < end &&
               string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        while (end > start &&
               string.IsNullOrWhiteSpace(lines[end - 1]))
        {
            end--;
        }

        return string.Join("\n", lines[start..end]);
    }
}