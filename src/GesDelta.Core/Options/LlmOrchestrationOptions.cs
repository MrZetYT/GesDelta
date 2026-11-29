namespace GesDelta.Core.Options;

public class LlmOrchestrationOptions
{
    public int CallTimeoutSec { get; set; } = 120;

    public int NetworkRetries { get; set; } = 3;

    public int[] NetworkPausesSec { get; set; } = [];

    public int RateLimitRetries { get; set; } = 3;

    public int[] RateLimitPausesSec { get; set; } = [];

    public LlmModelOptions[] Chain { get; set; } = [];

    public int? MaxTokensPerRun { get; set; }
}