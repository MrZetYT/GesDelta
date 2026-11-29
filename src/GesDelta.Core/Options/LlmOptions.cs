namespace GesDelta.Core.Options;

public class LlmOptions
{
    public LlmProviderOptions OpenRouter { get; set; } = new()
    {
        Endpoint = "https://openrouter.ai/api/v1"
    };

    public LlmProviderOptions Ollama { get; set; } = new()
    {
        Endpoint = "http://localhost:11434"
    };

    public LlmProfilesOptions Profiles { get; set; } = new();
}