namespace GesDelta.Core.Options;

public class LlmProfilesOptions
{
    public LlmProfileOptions Analyzer { get; set; } = new()
    {
        Temperature = 0.2,
        MaxOutputTokens = 2000
    };

    public LlmProfileOptions QaParse { get; set; } = new()
    {
        Temperature = 0.0,
        MaxOutputTokens = 300
    };

    public LlmProfileOptions QaExplain { get; set; } = new()
    {
        Temperature = 0.3,
        MaxOutputTokens = 800
    };
}