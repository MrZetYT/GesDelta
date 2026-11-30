using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tests.Support;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class RecordedTraceTests
{
    [Test]
    [Explicit("Requires a locally recorded LLM trace.")]
    public async Task Offline_FlareRejectedQuote_RemainsRejected()
    {
        var path = Environment.GetEnvironmentVariable(
            "GESDELTA_REPLAY_TRACE");

        Assert.That(path, Is.Not.Null.And.Not.Empty);
        Assert.That(File.Exists(path), Is.True);

        var json = await File.ReadAllTextAsync(path!);

        var trace = JsonSerializer.Deserialize<LlmTrace>(
            json,
            new JsonSerializerOptions(
                JsonSerializerDefaults.Web));

        Assert.That(trace, Is.Not.Null);

        var replay = new LlmTraceReplay(
            new Critic(
                new CriticOptions(),
                new DescriptionOptions()),
            LlmResponseCleaner.CleanJson);

        var result = replay.Offline(trace!);

        Assert.Multiple(() =>
        {
            Assert.That(trace!.RunId, Is.EqualTo(10));
            Assert.That(trace.ChangeId, Is.EqualTo(8));

            Assert.That(result.Attempt.IsSuccess, Is.True);

            Assert.That(
                result.OriginalVerdict!.Ok,
                Is.False);

            Assert.That(
                result.CurrentVerdict!.Ok,
                Is.False);

            Assert.That(
                result.CurrentVerdict.Reason,
                Does.Contain("[4]"));

            Assert.That(
                result.CurrentVerdict.Reason,
                Is.EqualTo(result.OriginalVerdict.Reason));
        });

        TestContext.Out.WriteLine(
            $"Original: {result.OriginalVerdict}");

        TestContext.Out.WriteLine(
            $"Replayed: {result.CurrentVerdict}");
    }
}