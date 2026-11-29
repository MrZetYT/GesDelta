using GesDelta.Core.Models;

namespace GesDelta.Core.Options;

public class LlmProfileOptions
{
    public double Temperature { get; set; }

    public int MaxOutputTokens { get; set; }

    public LlmProfile ToProfile(int callTimeoutSec) =>
        new(
            Temperature,
            MaxOutputTokens,
            callTimeoutSec);
}