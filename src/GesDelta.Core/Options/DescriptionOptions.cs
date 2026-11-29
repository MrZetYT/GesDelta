namespace GesDelta.Core.Options;

public sealed class DescriptionOptions
{
    public const string SectionName = "Description";

    public int SummaryMaxChars { get; set; } = 400;

    public int ContentMaxChars { get; set; } = 2000;
}