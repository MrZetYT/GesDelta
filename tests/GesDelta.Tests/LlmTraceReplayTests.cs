using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tests.Support;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class LlmTraceReplayTests
{
    private const string ValidJson = """
        {
          "ok": true,
          "relevant": false,
          "summary": "Материал не относится к теме.",
          "claims": [],
          "confirms": [],
          "operations": []
        }
        """;

    private static readonly LlmProfile Profile =
        new(0.2, 2000, 120);

    private static AnalyzerRequest CreateRequest() =>
        new(
            ChangeId: 45,
            Topic: "Искусственный интеллект",
            Kind: ChangeKind.New,
            Material: new AnalyzerMaterial(
                "Article",
                "https://example.com/article",
                null),
            Text: "Unrelated material.",
            TextIsFragment: false,
            Description: AnalyzerDescription.Empty,
            ExistingClaims: [],
            Feedback: null);

    private static LlmTrace CreateTrace()
    {
        var user = "Analyze the input below.\n" +
                   JsonSerializer.Serialize(
                       CreateRequest(),
                       new JsonSerializerOptions(
                           JsonSerializerDefaults.Web));

        return new LlmTrace(
            RunId: 123,
            ChangeId: 45,
            Attempt: 1,
            Model: "original-model",
            PromptVersion: 2,
            System: "Original system prompt",
            User: user,
            RawResponse: "```json\n" + ValidJson + "\n```",
            CleanedResponse: ValidJson,
            CriticVerdict: CriticResult.Accepted,
            Tokens: 100,
            DurationMs: 1500,
            FinishReason: "stop",
            CompletionOk: true,
            CompletionReason: null);
    }

    private static ICritic CreateCritic() =>
        new Critic(
            new CriticOptions(),
            new DescriptionOptions());

    private static LlmTraceReplay CreateReplay() =>
        new(
            CreateCritic(),
            raw => raw
                .Replace("```json", "")
                .Replace("```", "")
                .Trim());

    [Test]
    public void Offline_ValidTrace_IsAccepted()
    {
        var result = CreateReplay().Offline(CreateTrace());

        Assert.Multiple(() =>
        {
            Assert.That(result.Attempt.IsSuccess, Is.True);

            Assert.That(
                result.CurrentVerdict!.Ok,
                Is.True);

            Assert.That(
                result.OriginalVerdict!.Ok,
                Is.True);

            Assert.That(
                result.Attempt.Response!.Relevant,
                Is.False);
        });
    }

    [Test]
    public void Offline_RecleansRawResponse()
    {
        var trace = CreateTrace() with
        {
            CleanedResponse = "{broken"
        };

        var result = CreateReplay().Offline(trace);

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Attempt.Completion.Text,
                Is.EqualTo(ValidJson));

            Assert.That(
                result.CurrentVerdict!.Ok,
                Is.True);
        });
    }

    [Test]
    public void Offline_CanProduceDifferentVerdict()
    {
        var trace = CreateTrace() with
        {
            RawResponse = "{broken"
        };

        var result = CreateReplay().Offline(trace);

        Assert.Multiple(() =>
        {
            Assert.That(result.OriginalVerdict!.Ok, Is.True);

            Assert.That(result.CurrentVerdict!.Ok, Is.False);

            Assert.That(
                result.CurrentVerdict.Reason,
                Does.Contain("[1]"));
        });
    }

    [Test]
    public void Offline_PreservesLengthFailure()
    {
        var trace = CreateTrace() with
        {
            CompletionOk = false,
            CompletionReason = "length",
            FinishReason = "length",
            RawResponse = "{",
            CleanedResponse = "{"
        };

        var result = CreateReplay().Offline(trace);

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Attempt.Completion.Reason,
                Is.EqualTo("length"));

            Assert.That(
                result.CurrentVerdict!.Ok,
                Is.False);

            Assert.That(
                result.CurrentVerdict.Reason,
                Does.Contain("[1]"));
        });
    }

    [Test]
    public void Offline_TransportFailure_DoesNotInvokeCritic()
    {
        var trace = CreateTrace() with
        {
            CompletionOk = false,
            CompletionReason = "network",
            RawResponse = null,
            CleanedResponse = null,
            CriticVerdict = null
        };

        var result = CreateReplay().Offline(trace);

        Assert.Multiple(() =>
        {
            Assert.That(result.Attempt.IsSuccess, Is.False);

            Assert.That(
                result.Attempt.Reason,
                Is.EqualTo("network"));

            Assert.That(
                result.CurrentVerdict,
                Is.Null);
        });
    }

    [Test]
    public void Offline_MissingRawResponse_IsRejected()
    {
        var trace = CreateTrace() with
        {
            RawResponse = null
        };

        Assert.Throws<InvalidOperationException>(
            () => CreateReplay().Offline(trace));
    }

    [Test]
    public void Offline_RestoresEffectiveAnalyzerRequest()
    {
        var trace = CreateTrace();

        var result = CreateReplay().Offline(trace);

        var request = result.Attempt.EffectiveRequest;

        Assert.Multiple(() =>
        {
            Assert.That(
                request.ChangeId,
                Is.EqualTo(trace.ChangeId));

            Assert.That(
                request.Topic,
                Is.EqualTo(CreateRequest().Topic));

            Assert.That(
                request.Text,
                Is.EqualTo(CreateRequest().Text));

            Assert.That(
                request.Material.Url,
                Is.EqualTo(CreateRequest().Material.Url));
        });
    }

    [Test]
    public async Task Live_SendsSavedPromptsAndUsesNewResponse()
    {
        var trace = CreateTrace();

        var client = new RecordingClient(
            new LlmResult(
                true,
                ValidJson,
                null,
                75,
                "new-model",
                ValidJson,
                "stop"));

        var result = await CreateReplay().LiveAsync(
            trace,
            client,
            Profile,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(client.Calls, Is.EqualTo(1));

            Assert.That(
                client.LastRequest!.System,
                Is.EqualTo(trace.System));

            Assert.That(
                client.LastRequest.User,
                Is.EqualTo(trace.User));

            Assert.That(
                client.LastRequest.JsonSchema,
                Is.EqualTo(AnalyzerJsonSchema.Value));

            Assert.That(
                client.LastRequest.Profile,
                Is.EqualTo(Profile));

            Assert.That(
                result.Attempt.Completion.ModelUsed,
                Is.EqualTo("new-model"));

            Assert.That(
                result.Attempt.Completion.TokensUsed,
                Is.EqualTo(75));

            Assert.That(
                result.CurrentVerdict!.Ok,
                Is.True);
        });
    }

    [Test]
    public void Factory_PreservesAttemptData()
    {
        var trace = CreateTrace();

        var replayed = CreateReplay().Offline(trace);

        var restored = LlmTraceFactory.Create(
            runId: trace.RunId,
            attemptNumber: trace.Attempt,
            result: replayed.Attempt,
            verdict: replayed.CurrentVerdict,
            duration: TimeSpan.FromMilliseconds(
                trace.DurationMs));

        Assert.That(restored, Is.EqualTo(trace));
    }

    private sealed class RecordingClient(
        LlmResult result) : ILlmClient
    {
        public int Calls { get; private set; }

        public LlmRequest? LastRequest { get; private set; }

        public Task<LlmResult> CompleteAsync(
            LlmRequest request,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            Calls++;
            LastRequest = request;

            return Task.FromResult(result);
        }
    }
}