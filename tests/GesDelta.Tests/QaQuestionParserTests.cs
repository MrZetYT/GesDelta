using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tests.Fakes;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace GesDelta.Tests;

[TestFixture]
public class QaQuestionParserTests
{
    private const string Valid = """{"type":"WhatChanged","params":{"period":"sinceLastRun","terms":[]}}""";
    private static LlmResult Ok(string text) => new(true, text, null, 12, "fake", text);
    private static LlmResult Fail(string reason) => new(false, null, reason, 3, "fake");

    private sealed class LocalClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 10, 8, 22, 30, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("Test+03", TimeSpan.FromHours(3), "Test+03", "Test+03");
    }

    private sealed class MemoryTraces : IQaTraceStore
    {
        public List<QaTrace> Writes { get; } = [];
        public Task<string?> WriteQaAsync(QaTrace trace, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Writes.Add(trace);
            return Task.FromResult<string?>(null);
        }
    }

    private static QaQuestionParser Create(FakeLlmClient client, IQaTraceStore traces) =>
        new(client, new QaOutputContract(), traces,
            new QaLlmOptions().ToProfile(new LlmProfilesOptions().QaParse), 5,
            new LocalClock(), NullLogger<QaQuestionParser>.Instance);

    [Test]
    public async Task Parse_UsesLocalTodayAndProfileAndTrace()
    {
        var client = new FakeLlmClient(Ok(Valid));
        var traces = new MemoryTraces();
        var result = await Create(client, traces).ParseAsync("Что изменилось?", CancellationToken.None);
        Assert.That(result.Question!.Type, Is.EqualTo(QaQuestionType.WhatChanged));
        Assert.That(result.TokensUsed, Is.EqualTo(12));
        var request = client.Requests.Single();
        using var user = JsonDocument.Parse(request.User);
        Assert.That(user.RootElement.GetProperty("today").GetString(), Is.EqualTo("2026-10-09"));
        Assert.That(user.RootElement.GetProperty("question").GetString(), Is.EqualTo("Что изменилось?"));
        Assert.That(request.Profile.CallTimeoutSec, Is.EqualTo(60));
        Assert.That(request.Profile.MaxOutputTokens, Is.EqualTo(300));
        Assert.That(request.Profile.Temperature, Is.Zero);
        Assert.That(request.Profile.NetworkPausesSec, Is.EqualTo(new[] { 5 }));
        Assert.That(request.Profile.RateLimitPausesSec, Is.EqualTo(new[] { 5 }));
        Assert.That(traces.Writes.Single().Calls.Single().PromptVersion, Is.EqualTo(QaParsePrompt.Version));
        Assert.That(result.QaId, Is.EqualTo(traces.Writes.Single().QaId));
        Assert.That(QaParsePrompt.Version, Is.GreaterThan(0));
    }

    [Test]
    public async Task Parse_RetriesInvalidJsonOnceWithFeedback()
    {
        var client = new FakeLlmClient(Ok("{}"), Ok(Valid));
        var traces = new MemoryTraces();
        var result = await Create(client, traces).ParseAsync("question", CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Parsed));
        Assert.That(result.TokensUsed, Is.EqualTo(24));
        Assert.That(client.CallCount, Is.EqualTo(2));
        using var user = JsonDocument.Parse(client.Requests[1].User);
        Assert.That(user.RootElement.GetProperty("feedback").GetString(), Is.Not.Empty);
        Assert.That(traces.Writes[0].QaId, Is.EqualTo(traces.Writes[1].QaId));
        Assert.That(traces.Writes[1].Calls.Select(x => x.ValidationStatus), Is.EqualTo(new[] { QaParseStatus.Invalid, QaParseStatus.Parsed }));
    }

    [TestCase("length")]
    [TestCase("empty")]
    public async Task Parse_RetriesMalformedCompletion(string reason)
    {
        var client = new FakeLlmClient(Fail(reason), Ok(Valid));
        var result = await Create(client, new MemoryTraces()).ParseAsync("question", CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Parsed));
        Assert.That(client.CallCount, Is.EqualTo(2));
    }

    [Test]
    public async Task Parse_StopsAfterTwoInvalidResults()
    {
        var client = new FakeLlmClient(Ok("{}"), Ok("{}"));
        var result = await Create(client, new MemoryTraces()).ParseAsync("question", CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Invalid));
        Assert.That(client.CallCount, Is.EqualTo(2));
    }

    [TestCase("all_models_unavailable")]
    [TestCase("rate_limit")]
    [TestCase("timeout")]
    public async Task Parse_UnavailableIsNotInvalidOrNoData(string reason)
    {
        var client = new FakeLlmClient(Fail(reason));
        var result = await Create(client, new MemoryTraces()).ParseAsync("question", CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.ModelUnavailable));
        Assert.That(client.CallCount, Is.EqualTo(1));
    }

    [Test]
    public void Parse_CancellationDoesNotCallModel()
    {
        var client = new FakeLlmClient();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(async () => await Create(client, new MemoryTraces()).ParseAsync("question", cts.Token));
        Assert.That(client.CallCount, Is.Zero);
    }

    [Test]
    public void Options_BindWithoutAppendingDefaultPauses()
    {
        var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "cli-appsettings.json")).Build();
        var options = new QaOptions();
        configuration.GetSection("Qa").Bind(options);
        Assert.That(options.IsValid(), Is.True);
        Assert.That(options.Llm.NetworkPauses, Is.EqualTo(new[] { 5 }));
        Assert.That(options.Llm.RateLimitPauses, Is.EqualTo(new[] { 5 }));
    }
    
    [Test]
    public async Task Parse_PreservesUnicodeInPrompt()
    {
        const string question =
            "Когда впервые появилось понятие «нейросимвольный»?";

        var client = new FakeLlmClient(Ok(Valid));
        var traces = new MemoryTraces();

        await Create(client, traces)
            .ParseAsync(question, CancellationToken.None);

        var request = client.Requests.Single();

        Assert.That(request.User, Does.Contain("нейросимвольный"));
        Assert.That(request.User, Does.Not.Contain("\\u043D"));

        using var json = JsonDocument.Parse(request.User);

        Assert.That(
            json.RootElement.GetProperty("question").GetString(),
            Is.EqualTo(question));
    }
}
