using System.Text.Json;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class LlmTraceStoreTests
{
    private string _root = null!;

    private static readonly DateTimeOffset Now =
        new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "GesDelta.Tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        Directory.Delete(_root, recursive: true);
    }

    private LlmTraceStore CreateStore(bool enabled = true) =>
        new(
            new LlmTraceOptions
            {
                Dir = _root,
                RetainDays = 30,
                TraceLlm = enabled
            },
            new FixedTimeProvider());

    private static LlmTrace CreateTrace(int attempt = 1) =>
        new(
            RunId: 123,
            ChangeId: 45,
            Attempt: attempt,
            Model: "fake-model",
            PromptVersion: 2,
            System: "System prompt",
            User: "Пользовательский промпт",
            RawResponse: "```json\n{}\n```",
            CleanedResponse: "{}",
            CriticVerdict: CriticResult.Accepted,
            Tokens: 100,
            DurationMs: 1500,
            FinishReason: "stop",
            CompletionOk: true,
            CompletionReason: null);

    [Test]
    public async Task Write_CreatesDocumentedPath()
    {
        var store = CreateStore();

        var path = await store.WriteAsync(
            CreateTrace(), CancellationToken.None);

        var expected = Path.Combine(
            _root, "llm", "123", "change-45-try-1.json");

        Assert.Multiple(() =>
        {
            Assert.That(path, Is.EqualTo(expected));
            Assert.That(File.Exists(expected), Is.True);
        });
    }

    [Test]
    public async Task WriteAndRead_PreservesTrace()
    {
        var store = CreateStore();
        var original = CreateTrace();

        await store.WriteAsync(
            original, CancellationToken.None);

        var restored = await store.ReadAsync(
            123, 45, 1, CancellationToken.None);

        Assert.That(restored, Is.EqualTo(original));
    }

    [Test]
    public async Task Write_UsesDocumentedJsonFieldNames()
    {
        var store = CreateStore();

        var path = await store.WriteAsync(
            CreateTrace(), CancellationToken.None);

        using var document = JsonDocument.Parse(
            await File.ReadAllTextAsync(path!));

        var root = document.RootElement;

        Assert.Multiple(() =>
        {
            Assert.That(
                root.GetProperty("runId").GetInt64(),
                Is.EqualTo(123L));

            Assert.That(
                root.GetProperty("changeId").GetInt64(),
                Is.EqualTo(45L));

            Assert.That(
                root.GetProperty("attempt").GetInt32(),
                Is.EqualTo(1));

            Assert.That(
                root.GetProperty("promptVersion").GetInt32(),
                Is.EqualTo(2));

            Assert.That(
                root.GetProperty("rawResponse").GetString(),
                Is.EqualTo(CreateTrace().RawResponse));

            Assert.That(
                root.GetProperty("cleanedResponse").GetString(),
                Is.EqualTo("{}"));

            Assert.That(
                root.GetProperty("criticVerdict")
                    .GetProperty("ok").GetBoolean(),
                Is.True);

            Assert.That(
                root.GetProperty("durationMs").GetInt64(),
                Is.EqualTo(1500L));

            Assert.That(
                root.GetProperty("finishReason").GetString(),
                Is.EqualTo("stop"));
        });
    }

    [Test]
    public async Task Write_Disabled_DoesNotCreateFile()
    {
        var path = await CreateStore(false).WriteAsync(
            CreateTrace(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(path, Is.Null);

            Assert.That(
                Directory.GetFiles(
                    _root, "*", SearchOption.AllDirectories),
                Is.Empty);
        });
    }

    [Test]
    public async Task Write_DifferentAttempts_CreateSeparateFiles()
    {
        var store = CreateStore();

        var first = await store.WriteAsync(
            CreateTrace(1), CancellationToken.None);

        var second = await store.WriteAsync(
            CreateTrace(2), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(File.Exists(first), Is.True);
            Assert.That(File.Exists(second), Is.True);
        });
    }

    [Test]
    public async Task Write_DuplicateTrace_IsRejected()
    {
        var store = CreateStore();

        var original = CreateTrace();

        await store.WriteAsync(
            original, CancellationToken.None);

        Assert.ThrowsAsync<IOException>(
            async () => await store.WriteAsync(
                original with { Tokens = 999 },
                CancellationToken.None));

        var restored = await store.ReadAsync(
            123, 45, 1, CancellationToken.None);

        Assert.That(restored.Tokens, Is.EqualTo(100));

        Assert.That(
            Directory.GetFiles(
                _root, "*.tmp", SearchOption.AllDirectories),
            Is.Empty);
    }

    [Test]
    public async Task Write_TransportFailure_PreservesNullVerdict()
    {
        var store = CreateStore();

        var original = CreateTrace() with
        {
            RawResponse = null,
            CleanedResponse = null,
            CriticVerdict = null,
            FinishReason = null,
            CompletionOk = false,
            CompletionReason = "timeout"
        };

        await store.WriteAsync(
            original, CancellationToken.None);

        var restored = await store.ReadAsync(
            123, 45, 1, CancellationToken.None);

        Assert.That(restored, Is.EqualTo(original));
    }

    [Test]
    public async Task DeleteExpired_RemovesOnlyOldTraces()
    {
        var store = CreateStore();

        var old = await store.WriteAsync(
            CreateTrace(1), CancellationToken.None);

        var boundary = await store.WriteAsync(
            CreateTrace(2), CancellationToken.None);

        var recent = await store.WriteAsync(
            CreateTrace(3), CancellationToken.None);

        File.SetLastWriteTimeUtc(
            old!, Now.UtcDateTime.AddDays(-31));

        File.SetLastWriteTimeUtc(
            boundary!, Now.UtcDateTime.AddDays(-30));

        File.SetLastWriteTimeUtc(
            recent!, Now.UtcDateTime.AddDays(-29));

        var deleted = store.DeleteExpired();

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.EqualTo(1));
            Assert.That(File.Exists(old), Is.False);
            Assert.That(File.Exists(boundary), Is.True);
            Assert.That(File.Exists(recent), Is.True);
        });
    }

    [Test]
    public void DeleteExpired_MissingDirectory_ReturnsZero()
    {
        Assert.That(
            CreateStore().DeleteExpired(),
            Is.Zero);
    }

    [Test]
    public void Write_Cancelled_DoesNotCreateFile()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await CreateStore().WriteAsync(
                CreateTrace(), cts.Token));

        Assert.That(
            Directory.GetFiles(
                _root, "*", SearchOption.AllDirectories),
            Is.Empty);
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}