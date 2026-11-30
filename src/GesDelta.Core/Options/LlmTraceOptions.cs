namespace GesDelta.Core.Options;

public sealed class LlmTraceOptions
{
    public const string SectionName = "Logging";

    public string Dir { get; set; } =
        "%LOCALAPPDATA%/GesDelta/logs";

    public int RetainDays { get; set; } = 30;

    public bool TraceLlm { get; set; } = true;
}