namespace GesDelta.Core.Models;

public sealed record AnalyzerOperation(
    string Op,
    string Content,
    string? Title = null,
    string? SectionId = null);

public static class AnalyzerOperationKinds
{
    public const string AddSection = "add_section";

    public const string AppendToSection = "append_to_section";
}