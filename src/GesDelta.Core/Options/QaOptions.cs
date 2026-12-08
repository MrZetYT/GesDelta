using GesDelta.Core.Models;

namespace GesDelta.Core.Options;

public sealed class QaOptions
{
    public int MaxTerms { get; set; } = 5;
    public int MaxListItems { get; set; } = 10;
    public int ContextMaxChars { get; set; } = 12000;
    public QaLlmOptions Llm { get; set; } = new();

    public bool IsValid() => MaxTerms is >= 1 and <= 5 &&
        MaxListItems is >= 1 and <= 10 && ContextMaxChars > 0 &&
        Llm is not null && Llm.IsValid();
}

public sealed class QaLlmOptions
{
    public int NetworkRetries { get; set; } = 1;
    public int[]? NetworkPausesSec { get; set; }
    public int RateLimitRetries { get; set; } = 1;
    public int[]? RateLimitPausesSec { get; set; }
    public int CallTimeoutSec { get; set; } = 60;

    public int[] NetworkPauses => NetworkPausesSec ?? (NetworkRetries == 0 ? Array.Empty<int>() : new[] { 5 });
    public int[] RateLimitPauses => RateLimitPausesSec ?? (RateLimitRetries == 0 ? Array.Empty<int>() : new[] { 5 });

    public bool IsValid() => CallTimeoutSec > 0 &&
        NetworkRetries == NetworkPauses.Length && NetworkPauses.All(x => x >= 0) &&
        RateLimitRetries == RateLimitPauses.Length && RateLimitPauses.All(x => x >= 0);

    public LlmProfile ToProfile(LlmProfileOptions profile) =>
        profile.ToProfile(CallTimeoutSec) with
        {
            NetworkPausesSec = NetworkPauses.ToArray(),
            RateLimitPausesSec = RateLimitPauses.ToArray()
        };
}
