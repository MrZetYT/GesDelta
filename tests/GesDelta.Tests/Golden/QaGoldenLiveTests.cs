using GesDelta.Agents;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GesDelta.Tests.Golden;

[TestFixture]
[Category("Live")]
[NonParallelizable]
public class QaGoldenLiveTests
{
    private sealed class GoldenClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [TestCaseSource(typeof(QaGoldenCases), nameof(QaGoldenCases.All))]
    public async Task Parse_MatchesExpectedProperties(QaGoldenCase testCase)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "cli-appsettings.json"))
            .AddEnvironmentVariables().Build();
        var key = configuration["OpenRouter:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
            Assert.Ignore("OpenRouter__ApiKey environment variable is not configured.");

        var llm = new LlmOptions();
        configuration.GetSection("Llm").Bind(llm);
        var orchestration = new LlmOrchestrationOptions();
        configuration.GetSection("Orchestration:Llm").Bind(orchestration);
        var qa = new QaOptions();
        configuration.GetSection("Qa").Bind(qa);
        Assert.That(qa.IsValid(), Is.True);
        // Real network timeouts use the system clock; the parser uses a fixed local date.
        using var client = LlmClientFactory.Create(llm, orchestration, key,
            TimeProvider.System, NullLogger<MeaiLlmClient>.Instance);
        var traceRoot = Path.Combine(Path.GetTempPath(), "GesDelta.Tests", "QaLive");
        var traces = new LlmTraceStore(new LlmTraceOptions { Dir = traceRoot, TraceLlm = true }, TimeProvider.System);
        var parser = new QaQuestionParser(client, new QaOutputContract(), traces,
            qa.Llm.ToProfile(llm.Profiles.QaParse), qa.MaxTerms, new GoldenClock(),
            NullLogger<QaQuestionParser>.Instance);
        var result = await parser.ParseAsync(testCase.Question, CancellationToken.None);
        TestContext.Progress.WriteLine($"Prompt v{QaParsePrompt.Version}; tokens={result.TokensUsed}; traces={traceRoot}");
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Parsed), result.Reason);
        var question = result.Question!;
        Assert.That(question.Type, Is.EqualTo(testCase.Type));
        Assert.That(question.Period, Is.EqualTo(testCase.Period));
        if (testCase.RussianStem is null)
        {
            Assert.That(question.Terms, Is.Empty);
        }
        else
        {
            var terms = question.Terms.Select(Normalize).ToArray();
            Assert.That(terms.Any(x => x.Contains(testCase.RussianStem, StringComparison.Ordinal)), Is.True, "Russian equivalent missing.");
            Assert.That(terms.Any(x => x.Contains(testCase.EnglishStem!, StringComparison.Ordinal)), Is.True, "English equivalent missing.");
        }
    }

    private static string Normalize(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
