using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GesDelta.Tests;

[TestFixture]
public class LlmRegistrationTests
{
    private static IConfiguration CreateConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Orchestration:Llm:Chain:0:Provider"] =
                        "OpenRouter",

                    ["Orchestration:Llm:Chain:0:Model"] =
                        "test-model",

                    ["Orchestration:Llm:Chain:0:StructuredOutput"] =
                        "true",

                    ["Orchestration:Llm:NetworkRetries"] =
                        "0",

                    ["Orchestration:Llm:RateLimitRetries"] =
                        "0",

                    ["Llm:OpenRouter:Endpoint"] =
                        "https://openrouter.ai/api/v1"
                })
            .Build();
    }

    private static ServiceProvider CreateProvider(
        IConfiguration configuration)
    {
        var services = new ServiceCollection();

        services.AddLogging();

        services.AddSingleton(TimeProvider.System);

        services.Configure<LlmOptions>(
            configuration.GetSection("Llm"));

        services.Configure<LlmOrchestrationOptions>(
            configuration.GetSection("Orchestration:Llm"));

        services.AddLlm(configuration);

        return services.BuildServiceProvider();
    }

    [Test]
    public void AddLlm_RegistersMeaiLlmClient()
    {
        using var provider =
            CreateProvider(CreateConfiguration());

        var client =
            provider.GetRequiredService<ILlmClient>();

        Assert.That(
            client,
            Is.TypeOf<MeaiLlmClient>());
    }

    [Test]
    public void AddLlm_RegistersSingleton()
    {
        using var provider =
            CreateProvider(CreateConfiguration());

        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();

        var first = firstScope.ServiceProvider
            .GetRequiredService<ILlmClient>();

        var second = secondScope.ServiceProvider
            .GetRequiredService<ILlmClient>();

        Assert.That(second, Is.SameAs(first));
    }

    [Test]
    public async Task AddLlm_MissingApiKey_ReturnsUnavailable()
    {
        using var provider =
            CreateProvider(CreateConfiguration());

        var client =
            provider.GetRequiredService<ILlmClient>();

        var result = await client.CompleteAsync(
            new LlmRequest(
                "System",
                "User",
                null,
                new LlmProfile(0.2, 100, 30)),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);

            Assert.That(
                result.Reason,
                Is.EqualTo("all_models_unavailable"));

            Assert.That(
                result.ModelUsed,
                Is.EqualTo("test-model"));
        });
    }

    [Test]
    public void AddLlm_UnsupportedProvider_ThrowsOnResolution()
    {
        var configuration = CreateConfiguration();

        configuration[
            "Orchestration:Llm:Chain:0:Provider"] =
            "Ollama";

        using var provider =
            CreateProvider(configuration);

        Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<ILlmClient>());
    }

    [Test]
    public void AddLlm_MultipleModels_ThrowsOnResolution()
    {
        var configuration = CreateConfiguration();

        configuration[
            "Orchestration:Llm:Chain:1:Provider"] =
            "OpenRouter";

        configuration[
            "Orchestration:Llm:Chain:1:Model"] =
            "second-model";

        using var provider =
            CreateProvider(configuration);

        Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<ILlmClient>());
    }
}
