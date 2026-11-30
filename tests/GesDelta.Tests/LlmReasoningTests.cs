using System.Text.Json;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;
using ChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace GesDelta.Tests;

[TestFixture]
public class LlmReasoningTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task Complete_ExplicitReasoning_ConfiguresRawOptions(
        bool enabled)
    {
        using var chat = new RecordingChatClient();

        using var client = CreateClient(chat, enabled);

        await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(chat.LastOptions, Is.Not.Null);

        var factory =
            chat.LastOptions!.RawRepresentationFactory;

        Assert.That(factory, Is.Not.Null);

        var raw = factory!(chat);

        Assert.That(raw,
            Is.TypeOf<ChatCompletionOptions>());

#pragma warning disable SCME0001
        var patch = ((ChatCompletionOptions)raw!).Patch;

        var found = patch.TryGetJson(
            "$.reasoning.enabled"u8,
            out var value);
#pragma warning restore SCME0001

        Assert.That(found, Is.True);

        using var document =
            JsonDocument.Parse(value);

        Assert.That(
            document.RootElement.GetBoolean(),
            Is.EqualTo(enabled));
    }

    [Test]
    public async Task Complete_DefaultReasoning_DoesNotConfigureRawOptions()
    {
        using var chat = new RecordingChatClient();

        using var client = CreateClient(chat, null);

        await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.That(
            chat.LastOptions!.RawRepresentationFactory,
            Is.Null);
    }

    [Test]
    public async Task Complete_Reasoning_PreservesProfileAndSchema()
    {
        using var chat = new RecordingChatClient();

        using var client = CreateClient(chat, false);

        await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(
                chat.LastOptions!.Temperature,
                Is.EqualTo(0.2f));

            Assert.That(
                chat.LastOptions.MaxOutputTokens,
                Is.EqualTo(4096));

            Assert.That(
                chat.LastOptions.ResponseFormat,
                Is.TypeOf<ChatResponseFormatJson>());

            Assert.That(
                chat.LastOptions.RawRepresentationFactory,
                Is.Not.Null);
        });
    }

    [Test]
    public async Task Complete_PreservesRawAndCleansResponse()
    {
        const string raw = """
            <think>Internal reasoning</think>
            ```json
            {"ok":true}
            ```
            """;

        using var chat = new RecordingChatClient(raw);

        using var client = CreateClient(chat, false);

        var result = await client.CompleteAsync(
            CreateRequest(),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);

            Assert.That(
                result.RawResponse,
                Is.EqualTo(raw));

            Assert.That(
                result.Text,
                Is.EqualTo("""{"ok":true}"""));
        });
    }

    private static MeaiLlmClient CreateClient(
        IChatClient chat,
        bool? reasoningEnabled) =>
        new(
            chat,
            new LlmModelOptions
            {
                Provider = "OpenRouter",
                Model = "test-model",
                StructuredOutput = true,
                ReasoningEnabled = reasoningEnabled
            },
            new LlmOrchestrationOptions
            {
                NetworkRetries = 0,
                NetworkPausesSec = [],
                RateLimitRetries = 0,
                RateLimitPausesSec = []
            },
            TimeProvider.System,
            NullLogger<MeaiLlmClient>.Instance);

    private static LlmRequest CreateRequest() =>
        new(
            "System",
            "User",
            """{"type":"object"}""",
            new LlmProfile(0.2, 4096, 120));

    private sealed class RecordingChatClient(
        string text = """{"ok":true}""") : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            LastOptions = options;

            return Task.FromResult(
                new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, text))
                {
                    FinishReason = ChatFinishReason.Stop
                });
        }

        public IAsyncEnumerable<ChatResponseUpdate>
            GetStreamingResponseAsync(
                IEnumerable<ChatMessage> messages,
                ChatOptions? options = null,
                CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object? GetService(
            Type serviceType,
            object? serviceKey = null) =>
            serviceKey is null &&
            serviceType.IsInstanceOfType(this)
                ? this
                : null;

        public void Dispose()
        {
        }
    }
}