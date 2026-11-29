namespace GesDelta.Core.Options;

public sealed class CriticOptions
{
    public const string SectionName = "Critic";

    public int QuoteMinChars { get; set; } = 20;

    public int QuoteMaxChars { get; set; } = 1000;
}