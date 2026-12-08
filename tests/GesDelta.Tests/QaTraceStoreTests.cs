using System.Text.Json;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class QaTraceStoreTests
{
    private string _root = null!;
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    [SetUp] public void SetUp() => Directory.CreateDirectory(_root = Path.Combine(Path.GetTempPath(), "GesDelta.QaTests", Guid.NewGuid().ToString("N")));
    [TearDown] public void TearDown() => Directory.Delete(_root, true);
    private LlmTraceStore Store(bool enabled = true) => new(new LlmTraceOptions { Dir = _root, RetainDays = 30, TraceLlm = enabled }, new Clock());
    private static QaTraceCall Call(int attempt) => new(1, attempt, "fake", 1, "system", "user", "raw", "clean", QaParseStatus.Invalid, "reason", 5, 10, "stop", true, null);

    [Test]
    public async Task Write_UpdatesOneFileWithAllCalls()
    {
        var store = Store();
        var id = Guid.NewGuid();
        var path = await store.WriteQaAsync(new(id, "question", [Call(1)]), CancellationToken.None);
        var updated = await store.WriteQaAsync(new(id, "question", [Call(1), Call(2)]), CancellationToken.None);
        Assert.That(updated, Is.EqualTo(path));
        Assert.That(path, Is.EqualTo(Path.Combine(_root, "llm", "qa", $"{id:N}.json")));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path!));
        Assert.That(json.RootElement.GetProperty("calls").GetArrayLength(), Is.EqualTo(2));
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(path!)!), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task Write_DisabledAndRetention()
    {
        Assert.That(await Store(false).WriteQaAsync(new(Guid.NewGuid(), "q", [Call(1)]), CancellationToken.None), Is.Null);
        var store = Store();
        var old = await store.WriteQaAsync(new(Guid.NewGuid(), "q", [Call(1)]), CancellationToken.None);
        var recent = await store.WriteQaAsync(new(Guid.NewGuid(), "q", [Call(1)]), CancellationToken.None);
        File.SetLastWriteTimeUtc(old!, Now.UtcDateTime.AddDays(-31));
        File.SetLastWriteTimeUtc(recent!, Now.UtcDateTime.AddDays(-29));
        Assert.That(store.DeleteExpired(), Is.EqualTo(1));
        Assert.That(File.Exists(old), Is.False);
        Assert.That(File.Exists(recent), Is.True);
    }
}
