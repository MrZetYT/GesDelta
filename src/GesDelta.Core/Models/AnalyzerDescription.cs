namespace GesDelta.Core.Models;

public sealed record AnalyzerDescription(
    IReadOnlyList<AnalyzerSection> Sections)
{
    public static AnalyzerDescription Empty { get; } =
        new(Array.Empty<AnalyzerSection>());
}

public sealed record AnalyzerSection(
    string SectionId,
    string Title,
    string Text);