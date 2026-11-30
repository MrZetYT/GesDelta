namespace GesDelta.Core.Options;

public class LlmModelOptions
{
    public string Provider { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public bool StructuredOutput { get; set; }

    public int? NumCtx { get; set; }
    
    public bool? ReasoningEnabled { get; set; }
}