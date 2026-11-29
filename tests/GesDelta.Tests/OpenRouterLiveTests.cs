using System.Text.Json;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GesDelta.Tests;

[TestFixture]
[Category("Live")]
public class OpenRouterLiveTests
{
    [Test]
    public async Task CompleteAsync_ReturnsStructuredJson()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(
                Path.Combine(
                    AppContext.BaseDirectory,
                    "cli-appsettings.json"),
                optional: false)
            .AddEnvironmentVariables()
            .Build();

        var apiKey = configuration["OpenRouter:ApiKey"];

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Ignore(
                "OpenRouter__ApiKey environment variable " +
                "is not configured.");
        }

        var llmOptions = new LlmOptions();

        configuration
            .GetSection("Llm")
            .Bind(llmOptions);

        var orchestrationOptions =
            new LlmOrchestrationOptions();

        configuration
            .GetSection("Orchestration:Llm")
            .Bind(orchestrationOptions);

        orchestrationOptions.NetworkRetries = 0;
        orchestrationOptions.NetworkPausesSec = [];

        orchestrationOptions.RateLimitRetries = 0;
        orchestrationOptions.RateLimitPausesSec = [];

        using var client = LlmClientFactory.Create(
            llmOptions,
            orchestrationOptions,
            apiKey,
            TimeProvider.System,
            NullLogger<MeaiLlmClient>.Instance);

        const string schema = """
            {
              "type": "object",
              "properties": {
                "answer": {
                  "type": "integer"
                }
              },
              "required": ["answer"],
              "additionalProperties": false
            }
            """;

        var request = new LlmRequest(
            System: "Return only the requested JSON object.",
            User: "Calculate 2 + 2. Put the result in answer.",
            JsonSchema: schema,
            Profile: new LlmProfile(
                Temperature: 0.0,
                MaxOutputTokens: 512,
                CallTimeoutSec: 60));

        var result = await client.CompleteAsync(
            request,
            CancellationToken.None);

        TestContext.Progress.WriteLine(
            $"Model: {result.ModelUsed}");

        TestContext.Progress.WriteLine(
            $"Tokens: {result.TokensUsed}");

        TestContext.Progress.WriteLine(
            $"Ok: {result.Ok}, Reason: {result.Reason}");

        Assert.That(
            result.Ok,
            Is.True,
            $"OpenRouter returned failure: {result.Reason}");

        var cleaned = LlmResponseCleaner.CleanJson(
            result.Text);

        TestContext.Progress.WriteLine(
            $"Cleaned response: {cleaned}");

        using var document = JsonDocument.Parse(cleaned);

        Assert.Multiple(() =>
        {
            Assert.That(
                document.RootElement
                    .GetProperty("answer")
                    .GetInt32(),
                Is.EqualTo(4));

            Assert.That(
                result.ModelUsed,
                Is.Not.Empty);

            Assert.That(
                result.TokensUsed,
                Is.GreaterThanOrEqualTo(0));
        });
    }
}
