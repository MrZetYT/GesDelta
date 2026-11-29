using GesDelta.Core.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GesDelta.Tests;

public class LlmOptionsTests
{
    private static IConfiguration LoadCliAppSettings() =>
        new ConfigurationBuilder()
            .AddJsonFile(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "cli-appsettings.json"),
                optional: false)
            .Build();

    [Test]
    public void CliAppSettings_LlmOrchestration_BindsRetrySettings()
    {
        var options = new LlmOrchestrationOptions();

        LoadCliAppSettings()
            .GetSection("Orchestration:Llm")
            .Bind(options);

        Assert.Multiple(() =>
        {
            Assert.That(
                options.CallTimeoutSec,
                Is.EqualTo(120));

            Assert.That(
                options.NetworkRetries,
                Is.EqualTo(3));

            Assert.That(
                options.NetworkPausesSec,
                Is.EqualTo(new[] { 5, 15, 45 }));

            Assert.That(
                options.RateLimitRetries,
                Is.EqualTo(3));

            Assert.That(
                options.RateLimitPausesSec,
                Is.EqualTo(new[] { 30, 60, 120 }));

            Assert.That(
                options.MaxTokensPerRun,
                Is.Null);
        });
    }

    [Test]
    public void CliAppSettings_Chain_ContainsOneOpenRouterModel()
    {
        var options = new LlmOrchestrationOptions();

        LoadCliAppSettings()
            .GetSection("Orchestration:Llm")
            .Bind(options);

        Assert.That(options.Chain, Has.Length.EqualTo(1));

        var model = options.Chain[0];

        Assert.Multiple(() =>
        {
            Assert.That(
                model.Provider,
                Is.EqualTo("OpenRouter"));

            Assert.That(
                model.Model,
                Is.Not.Empty);

            Assert.That(
                model.StructuredOutput,
                Is.True);

            Assert.That(
                model.NumCtx,
                Is.Null);
        });
    }

    [Test]
    public void CliAppSettings_Llm_BindsProviderEndpoints()
    {
        var options = new LlmOptions();

        LoadCliAppSettings()
            .GetSection("Llm")
            .Bind(options);

        Assert.Multiple(() =>
        {
            Assert.That(
                options.OpenRouter.Endpoint,
                Is.EqualTo("https://openrouter.ai/api/v1"));

            Assert.That(
                options.Ollama.Endpoint,
                Is.EqualTo("http://localhost:11434"));
        });
    }

    [Test]
    public void CliAppSettings_Llm_BindsProfiles()
    {
        var options = new LlmOptions();

        LoadCliAppSettings()
            .GetSection("Llm")
            .Bind(options);

        Assert.Multiple(() =>
        {
            Assert.That(
                options.Profiles.Analyzer.Temperature,
                Is.EqualTo(0.2));

            Assert.That(
                options.Profiles.Analyzer.MaxOutputTokens,
                Is.EqualTo(2000));

            Assert.That(
                options.Profiles.QaParse.Temperature,
                Is.Zero);

            Assert.That(
                options.Profiles.QaParse.MaxOutputTokens,
                Is.EqualTo(300));

            Assert.That(
                options.Profiles.QaExplain.Temperature,
                Is.EqualTo(0.3));

            Assert.That(
                options.Profiles.QaExplain.MaxOutputTokens,
                Is.EqualTo(800));
        });
    }

    [Test]
    public void CliAppSettings_Analyzer_BindsContextLimits()
    {
        var options = new AnalyzerOptions();

        LoadCliAppSettings()
            .GetSection("Analyzer")
            .Bind(options);

        Assert.Multiple(() =>
        {
            Assert.That(
                options.MaxTextChars,
                Is.EqualTo(24000));

            Assert.That(
                options.DescriptionMaxChars,
                Is.EqualTo(16000));
        });
    }

    [Test]
    public void ToProfile_CombinesGenerationSettingsAndTimeout()
    {
        var options = new LlmProfileOptions
        {
            Temperature = 0.2,
            MaxOutputTokens = 2000
        };

        var profile = options.ToProfile(120);

        Assert.Multiple(() =>
        {
            Assert.That(
                profile.Temperature,
                Is.EqualTo(0.2));

            Assert.That(
                profile.MaxOutputTokens,
                Is.EqualTo(2000));

            Assert.That(
                profile.CallTimeoutSec,
                Is.EqualTo(120));
        });
    }

    [Test]
    public void EmptyConfig_LlmOrchestration_HasNoChainOrPauses()
    {
        var options = new LlmOrchestrationOptions();

        var configuration =
            new ConfigurationBuilder().Build();

        configuration
            .GetSection("Orchestration:Llm")
            .Bind(options);

        Assert.Multiple(() =>
        {
            Assert.That(options.Chain, Is.Empty);
            Assert.That(options.NetworkPausesSec, Is.Empty);
            Assert.That(options.RateLimitPausesSec, Is.Empty);
            Assert.That(options.MaxTokensPerRun, Is.Null);
        });
    }

    [Test]
    public void ConfigurationBinding_SupportsMultipleModels()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Orchestration:Llm:Chain:0:Provider"] =
                        "OpenRouter",

                    ["Orchestration:Llm:Chain:0:Model"] =
                        "test-remote-model",

                    ["Orchestration:Llm:Chain:0:StructuredOutput"] =
                        "true",

                    ["Orchestration:Llm:Chain:1:Provider"] =
                        "Ollama",

                    ["Orchestration:Llm:Chain:1:Model"] =
                        "test-local-model",

                    ["Orchestration:Llm:Chain:1:NumCtx"] =
                        "16384"
                })
            .Build();

        var options = new LlmOrchestrationOptions();

        configuration
            .GetSection("Orchestration:Llm")
            .Bind(options);

        Assert.That(options.Chain, Has.Length.EqualTo(2));

        Assert.Multiple(() =>
        {
            Assert.That(
                options.Chain[0].Provider,
                Is.EqualTo("OpenRouter"));

            Assert.That(
                options.Chain[0].Model,
                Is.EqualTo("test-remote-model"));

            Assert.That(
                options.Chain[0].StructuredOutput,
                Is.True);

            Assert.That(
                options.Chain[1].Provider,
                Is.EqualTo("Ollama"));

            Assert.That(
                options.Chain[1].Model,
                Is.EqualTo("test-local-model"));

            Assert.That(
                options.Chain[1].NumCtx,
                Is.EqualTo(16384));
        });
    }

    [Test]
    public void OptionsPattern_ResolvesConfiguredValues()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Orchestration:Llm:CallTimeoutSec"] =
                        "90",

                    ["Orchestration:Llm:MaxTokensPerRun"] =
                        "10000",

                    ["Llm:Profiles:Analyzer:Temperature"] =
                        "0.1",

                    ["Llm:Profiles:Analyzer:MaxOutputTokens"] =
                        "1500",

                    ["Analyzer:MaxTextChars"] =
                        "18000"
                })
            .Build();

        var services = new ServiceCollection();

        services.Configure<LlmOrchestrationOptions>(
            configuration.GetSection("Orchestration:Llm"));

        services.Configure<LlmOptions>(
            configuration.GetSection("Llm"));

        services.Configure<AnalyzerOptions>(
            configuration.GetSection("Analyzer"));

        using var provider = services.BuildServiceProvider();

        var orchestration = provider
            .GetRequiredService<IOptions<LlmOrchestrationOptions>>()
            .Value;

        var llm = provider
            .GetRequiredService<IOptions<LlmOptions>>()
            .Value;

        var analyzer = provider
            .GetRequiredService<IOptions<AnalyzerOptions>>()
            .Value;

        var profile = llm.Profiles.Analyzer
            .ToProfile(orchestration.CallTimeoutSec);

        Assert.Multiple(() =>
        {
            Assert.That(
                profile.CallTimeoutSec,
                Is.EqualTo(90));

            Assert.That(
                profile.Temperature,
                Is.EqualTo(0.1));

            Assert.That(
                profile.MaxOutputTokens,
                Is.EqualTo(1500));

            Assert.That(
                orchestration.MaxTokensPerRun,
                Is.EqualTo(10000));

            Assert.That(
                analyzer.MaxTextChars,
                Is.EqualTo(18000));
        });
    }
}
