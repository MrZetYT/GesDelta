using System.ClientModel;
using System.ClientModel.Primitives;
using GesDelta.Core.Options;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;

namespace GesDelta.Tools;

public static class LlmClientFactory
{
    public static MeaiLlmClient Create(
        LlmOptions llmOptions,
        LlmOrchestrationOptions orchestrationOptions,
        string? openRouterApiKey,
        TimeProvider timeProvider,
        ILogger<MeaiLlmClient> logger)
    {
        if (orchestrationOptions.Chain.Length != 1)
        {
            throw new InvalidOperationException(
                "Exactly one LLM model must be configured " +
                "at the current implementation stage.");
        }

        var model = orchestrationOptions.Chain[0];

        if (!string.Equals(
                model.Provider,
                "OpenRouter",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Only the OpenRouter provider is currently supported.");
        }

        if (string.IsNullOrWhiteSpace(model.Model) ||
            model.Model.StartsWith('<'))
        {
            throw new InvalidOperationException(
                "Orchestration:Llm:Chain:0:Model " +
                "must contain a valid model identifier.");
        }

        if (!Uri.TryCreate(
                llmOptions.OpenRouter.Endpoint,
                UriKind.Absolute,
                out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                "Llm:OpenRouter:Endpoint must be " +
                "a valid HTTPS endpoint.");
        }

        if (string.IsNullOrWhiteSpace(openRouterApiKey))
        {
            logger.LogWarning(
                "OpenRouter API key is not configured. " +
                "LLM requests will be unavailable.");

            return new MeaiLlmClient(
                chatClient: null,
                model,
                orchestrationOptions,
                timeProvider,
                logger);
        }

        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = endpoint,

            RetryPolicy = new ClientRetryPolicy(0),

            NetworkTimeout = Timeout.InfiniteTimeSpan
        };

        var openAiClient = new OpenAIClient(
            new ApiKeyCredential(openRouterApiKey),
            clientOptions);

        IChatClient chatClient = openAiClient
            .GetChatClient(model.Model)
            .AsIChatClient();

        try
        {
            return new MeaiLlmClient(
                chatClient,
                model,
                orchestrationOptions,
                timeProvider,
                logger);
        }
        catch
        {
            chatClient.Dispose();
            throw;
        }
    }
}
