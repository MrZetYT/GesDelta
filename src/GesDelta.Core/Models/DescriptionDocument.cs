namespace GesDelta.Core.Models;

public sealed class DescriptionDocument
{
    private readonly IReadOnlyList<DescriptionSection> _sections;

    public string Topic { get; }

    public IReadOnlyList<DescriptionSection> Sections => _sections;

    public bool IsEmpty => _sections.Count == 0;

    public DescriptionDocument(
        string topic,
        IEnumerable<DescriptionSection> sections)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(sections);

        if (topic.Contains('\r') || topic.Contains('\n'))
        {
            throw new ArgumentException(
                "Topic must be a single line.", nameof(topic));
        }

        Topic = topic.Trim();

        var items = sections.ToArray();

        var sectionIds = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var section in items)
        {
            ArgumentNullException.ThrowIfNull(section);

            if (!sectionIds.Add(section.SectionId))
            {
                throw new ArgumentException(
                    $"Duplicate section: {section.SectionId}",
                    nameof(sections));
            }
        }

        _sections = Array.AsReadOnly(items);
    }

    public static DescriptionDocument Empty(string topic) =>
        new(topic, Array.Empty<DescriptionSection>());

    public DescriptionSection? FindSection(string sectionId) =>
        _sections.FirstOrDefault(
            section => section.SectionId == sectionId);

    public bool ContainsSection(string sectionId) =>
        FindSection(sectionId) is not null;

    public IReadOnlyList<long> GetClaimIds() =>
        _sections
            .SelectMany(section =>
                ClaimMarkers.ExtractIds(section.Text))
            .Distinct()
            .ToArray();

    public AnalyzerDescription ToAnalyzerDescription() =>
        new(
            _sections.Select(section =>
                new AnalyzerSection(
                    section.SectionId,
                    section.Title,
                    section.Text))
                .ToArray());
}