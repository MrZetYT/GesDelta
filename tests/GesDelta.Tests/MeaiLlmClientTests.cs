using System.ClientModel;
using System.Net;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tests.Fakes;
using GesDelta.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace GesDelta.Tests;

[TestFixture]
public class MeaiLlmClientTests
{
    private const string Model = "test-model";

    private const string Schema = """
        {
          "type": "object",
          "properties": {
            "ok": { "type": "boolean" }
          },
          "required": ["ok"],
          "additionalProperties": false
        }
        """;

    private static LlmRequest CreateRequest(
        string? schema = null,
        int timeoutSec = 120) =>
        new(
            System: "Return JSON",
            User: "Analyze this material",
            JsonSchema: schema,
            Profile: new LlmProfile(
                Temperature: 0.2,
                MaxOutputTokens: 2000,
                CallTimeoutSec: timeoutSec));

    private static MeaiLlmClient CreateClient(
        IChatClient? chatClient,
        bool structuredOutput = true,
        int networkRetries = 3,
        int rateLimitRetries = 3,
        int pauseSec = 0)
    {
        return new MeaiLlmClient(
            chatClient,
            new LlmModelOptions
            {
                Provider = "OpenRouter",
                Model = Model,
                StructuredOutput = structuredOutput
            },
            new LlmOrchestrationOptions
            {
                NetworkRetries = networkRetries,
                NetworkPausesSec = Enumerable
                    .Repeat(pauseSec, networkRetries)
                    .ToArray(),

                RateLimitRetries = rateLimitRetries,
                RateLimitPausesSec = Enumerable
                    .Repeat(pauseSec, rateLimitRetries)
                    .ToArray()
            },
            TimeProvider.System,
            NullLogger<MeaiLlmClient>.Instance);
    }

    private static Func<
        CancellationToken, Task<ChatResponse>> Success(
            string text = "{\"ok\":true}",
            long tokens = 350,
            string model = Model)
    {
        return _ => Task.FromResult(
            new ChatResponse(
                new ChatMessage(
                    ChatRole.Assistant,
                    text))
            {
                ModelId = model,
                FinishReason = ChatFinishReason.Stop,
                Usage = new UsageDetails
                {
                    TotalTokenCount = tokens
                }
            });
    }

    private static Func<
        CancellationToken, Task<ChatResponse>> HttpFailure(
            int status)
    {
        return _ => Task.FromException<ChatResponse>(
            new HttpRequestException(
                "Test HTTP error",
                null,
                (HttpStatusCode)status));
    }

    private static Func<
        CancellationToken, Task<ChatResponse>> NetworkFailure()
    {
        return _ => Task.FromException<ChatResponse>(
            new HttpRequestException("Test network error"));
    }

    [TestCase(429)]
    [TestCase(503)]
    public async Task CompleteAsync_RequestProfileOverridesRetryCount(int status)
    {
        var chat = new ScriptedChatClient(HttpFailure(status), HttpFailure(status),
            HttpFailure(status), HttpFailure(status), Success());
        using var client = CreateClient(chat);
        var request = CreateRequest();
        request = request with { Profile = request.Profile with { NetworkPausesSec = [0], RateLimitPausesSec = [0] } };
        var result = await client.CompleteAsync(request, CancellationToken.None);
        Assert.That(result.Ok, Is.False);
        Assert.That(chat.CallCount, Is.EqualTo(2));
        var next = await client.CompleteAsync(CreateRequest(), CancellationToken.None);
        Assert.That(next.Ok, Is.True);
        Assert.That(chat.CallCount, Is.EqualTo(5));
    }

    [Test]
    public async Task CompleteAsync_ReturnsSuccessfulResult()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.Text, Is.EqualTo("{\"ok\":true}"));
            Assert.That(result.Reason, Is.Null);
            Assert.That(result.TokensUsed, Is.EqualTo(350));
            Assert.That(result.ModelUsed, Is.EqualTo(Model));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteAsync_MapsMessagesAndProfile()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(chat);

        await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        var messages = chat.Requests.Single();
        var options = chat.Options.Single()!;

        Assert.Multiple(() =>
        {
            Assert.That(messages, Has.Length.EqualTo(2));

            Assert.That(
                messages[0].Role,
                Is.EqualTo(ChatRole.System));

            Assert.That(
                messages[0].Text,
                Is.EqualTo("Return JSON"));

            Assert.That(
                messages[1].Role,
                Is.EqualTo(ChatRole.User));

            Assert.That(
                messages[1].Text,
                Is.EqualTo("Analyze this material"));

            Assert.That(
                options.Temperature,
                Is.EqualTo(0.2f));

            Assert.That(
                options.MaxOutputTokens,
                Is.EqualTo(2000));
        });
    }

    [Test]
    public async Task CompleteAsync_StructuredOutput_SetsSchema()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(
            chat,
            structuredOutput: true);

        await client.CompleteAsync(
            CreateRequest(Schema),
            CancellationToken.None);

        var format = chat.Options.Single()!.ResponseFormat;

        Assert.That(
            format,
            Is.TypeOf<ChatResponseFormatJson>());

        var jsonFormat = (ChatResponseFormatJson)format!;

        Assert.Multiple(() =>
        {
            Assert.That(jsonFormat.Schema.HasValue, Is.True);

            Assert.That(
                jsonFormat.Schema!.Value
                    .GetProperty("type")
                    .GetString(),
                Is.EqualTo("object"));

            Assert.That(
                chat.Requests.Single()[0].Text,
                Is.EqualTo("Return JSON"));
        });
    }

    [Test]
    public async Task CompleteAsync_TextSchema_AppendsToSystem()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(
            chat,
            structuredOutput: false);

        await client.CompleteAsync(
            CreateRequest(Schema),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(
                chat.Options.Single()!.ResponseFormat,
                Is.Null);

            Assert.That(
                chat.Requests.Single()[0].Text,
                Does.Contain(Schema));

            Assert.That(
                chat.Requests.Single()[1].Text,
                Is.EqualTo("Analyze this material"));
        });
    }

    [Test]
    public async Task CompleteAsync_WithoutSchema_UsesNoFormat()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(chat);

        await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(
            chat.Options.Single()!.ResponseFormat,
            Is.Null);
    }

    [Test]
    public async Task CompleteAsync_RetriesNetworkFailure()
    {
        var chat = new ScriptedChatClient(
            NetworkFailure(),
            NetworkFailure(),
            Success());

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(chat.CallCount, Is.EqualTo(3));
        });
    }

    [TestCase(429)]
    [TestCase(500)]
    [TestCase(502)]
    [TestCase(503)]
    public async Task CompleteAsync_RetriesTransientHttpErrors(
        int status)
    {
        var chat = new ScriptedChatClient(
            HttpFailure(status),
            Success());

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(chat.CallCount, Is.EqualTo(2));
        });
    }

    [TestCase(429, "rate_limit")]
    [TestCase(500, "server")]
    public async Task CompleteAsync_ExhaustsRetryBudget(
        int status,
        string reason)
    {
        var chat = new ScriptedChatClient(
            HttpFailure(status),
            HttpFailure(status),
            HttpFailure(status),
            HttpFailure(status));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo(reason));
            Assert.That(chat.CallCount, Is.EqualTo(4));
        });
    }

    [Test]
    public async Task CompleteAsync_UsesSeparateRetryCounters()
    {
        var chat = new ScriptedChatClient(
            NetworkFailure(),
            HttpFailure(429),
            HttpFailure(503),
            HttpFailure(429),
            Success());

        using var client = CreateClient(
            chat,
            networkRetries: 2,
            rateLimitRetries: 2);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(chat.CallCount, Is.EqualTo(5));
        });
    }

    [TestCase(400)]
    [TestCase(401)]
    [TestCase(403)]
    [TestCase(404)]
    public async Task CompleteAsync_DoesNotRetryPermanentErrors(
        int status)
    {
        var chat = new ScriptedChatClient(
            HttpFailure(status));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);

            Assert.That(
                result.Reason,
                Is.EqualTo("all_models_unavailable"));

            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteAsync_MapsSdkException()
    {
        var chat = new ScriptedChatClient(
            _ => Task.FromException<ChatResponse>(
                new ClientResultException(
                    "Test SDK transport error")));

        using var client = CreateClient(
            chat,
            networkRetries: 0);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo("network"));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteAsync_Length_ReturnsPartialText()
    {
        const string partial = "{\"ok\":true,";

        var chat = new ScriptedChatClient(
            _ => Task.FromResult(
                new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        partial))
                {
                    FinishReason = ChatFinishReason.Length,
                    Usage = new UsageDetails
                    {
                        TotalTokenCount = 2000
                    }
                }));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo("length"));
            Assert.That(result.Text, Is.EqualTo(partial));
            Assert.That(result.TokensUsed, Is.EqualTo(2000));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task CompleteAsync_Empty_ReturnsFailure(
        string text)
    {
        var chat = new ScriptedChatClient(
            Success(text));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo("empty"));
            Assert.That(result.TokensUsed, Is.EqualTo(350));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteAsync_UsesTokenCountFallback()
    {
        var chat = new ScriptedChatClient(
            _ => Task.FromResult(
                new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        "{}"))
                {
                    Usage = new UsageDetails
                    {
                        InputTokenCount = 100,
                        OutputTokenCount = 50
                    }
                }));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(result.TokensUsed, Is.EqualTo(150));
    }

    [Test]
    public async Task CompleteAsync_WithoutUsage_ReturnsZero()
    {
        var chat = new ScriptedChatClient(
            _ => Task.FromResult(
                new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        "{}"))));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.TokensUsed, Is.Zero);
            Assert.That(result.ModelUsed, Is.EqualTo(Model));
        });
    }

    [Test]
    public async Task CompleteAsync_PreservesRawResponse()
    {
        const string raw = """
            <think>Some reasoning</think>
            ```json
            {"ok":true}
            ```
            """;

        var chat = new ScriptedChatClient(
            Success(raw));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(result.Text, Is.EqualTo("""{"ok":true}"""));
    }

    [Test]
    public async Task CompleteAsync_UsesActualModelId()
    {
        var chat = new ScriptedChatClient(
            Success(model: "actual-model"));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(
            result.ModelUsed,
            Is.EqualTo("actual-model"));
    }

    [Test]
    public async Task CompleteAsync_Http408_ReturnsTimeout()
    {
        var chat = new ScriptedChatClient(
            HttpFailure(408));

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo("timeout"));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CompleteAsync_CallTimeout_ReturnsFailure()
    {
        var chat = new ScriptedChatClient(
            async ct =>
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    ct);

                return new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        "{}"));
            });

        using var client = CreateClient(chat);

        var result = await client.CompleteAsync(
            CreateRequest(timeoutSec: 1),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Is.EqualTo("timeout"));
            Assert.That(chat.CallCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void CompleteAsync_PreCancelled_Throws()
    {
        var chat = new ScriptedChatClient(Success());

        using var client = CreateClient(chat);
        using var cts = new CancellationTokenSource();

        cts.Cancel();

        Assert.CatchAsync<OperationCanceledException>(
            async () => await client.CompleteAsync(
                CreateRequest(),
                cts.Token));

        Assert.That(chat.CallCount, Is.Zero);
    }

    [Test]
    public void CompleteAsync_CancelledDuringCall_Throws()
    {
        using var cts = new CancellationTokenSource();

        var chat = new ScriptedChatClient(
            async ct =>
            {
                cts.Cancel();

                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    ct);

                return new ChatResponse(
                    new ChatMessage(
                        ChatRole.Assistant,
                        "{}"));
            });

        using var client = CreateClient(chat);

        Assert.CatchAsync<OperationCanceledException>(
            async () => await client.CompleteAsync(
                CreateRequest(),
                cts.Token));

        Assert.That(chat.CallCount, Is.EqualTo(1));
    }

    [Test]
    public void CompleteAsync_CancelledDuringRetryDelay_Throws()
    {
        using var cts = new CancellationTokenSource();

        var chat = new ScriptedChatClient(
            _ =>
            {
                cts.CancelAfter(TimeSpan.FromMilliseconds(100));

                return Task.FromException<ChatResponse>(
                    new HttpRequestException());
            },
            Success());

        using var client = CreateClient(
            chat,
            pauseSec: 30);

        Assert.CatchAsync<OperationCanceledException>(
            async () => await client.CompleteAsync(
                CreateRequest(),
                cts.Token));

        Assert.That(chat.CallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CompleteAsync_WithoutChatClient_IsUnavailable()
    {
        using var client = CreateClient(null);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);

            Assert.That(
                result.Reason,
                Is.EqualTo("all_models_unavailable"));

            Assert.That(result.TokensUsed, Is.Zero);
        });
    }

    [Test]
    public void Constructor_InvalidRetrySettings_Throws()
    {
        using var chat = new ScriptedChatClient();

        Assert.Throws<ArgumentException>(() =>
        {
            using var client = new MeaiLlmClient(
                chat,
                new LlmModelOptions
                {
                    Provider = "OpenRouter",
                    Model = Model
                },
                new LlmOrchestrationOptions
                {
                    NetworkRetries = 3,
                    NetworkPausesSec = [5, 15],

                    RateLimitRetries = 0,
                    RateLimitPausesSec = []
                },
                TimeProvider.System,
                NullLogger<MeaiLlmClient>.Instance);
        });
    }

    [Test]
    public void Dispose_DisposesInnerClient()
    {
        var chat = new ScriptedChatClient();

        var client = CreateClient(chat);

        client.Dispose();

        Assert.That(chat.IsDisposed, Is.True);
    }
}
