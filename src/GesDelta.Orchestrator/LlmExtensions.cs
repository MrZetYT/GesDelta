using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public static class LlmRegistrationExtensions
{
    public static IServiceCollection AddLlm(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<ILlmClient>(provider =>
        {
            var llmOptions = provider
                .GetRequiredService<IOptions<LlmOptions>>()
                .Value;

            var orchestrationOptions = provider
                .GetRequiredService<
                    IOptions<LlmOrchestrationOptions>>()
                .Value;

            var timeProvider = provider
                .GetRequiredService<TimeProvider>();

            var logger = provider
                .GetRequiredService<
                    ILogger<MeaiLlmClient>>();

            var apiKey =
                configuration["OpenRouter:ApiKey"];

            return LlmClientFactory.Create(
                llmOptions,
                orchestrationOptions,
                apiKey,
                timeProvider,
                logger);
        });

        return services;
    }
}