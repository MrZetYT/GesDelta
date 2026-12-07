using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Tests.Fakes;
using GesDelta.Tests.Support;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace GesDelta.Tests;

public class FixedRunPipelineTests : DbTestBase
{
    private const string Text = "Символический модуль проверяет логические ограничения результатов нейронной сети.";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private string _root = null!;

    [SetUp]
    public void CreateRoot()
    {
        _root = Path.Combine(Path.GetTempPath(), "GesDelta.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteRoot() => Directory.Delete(_root, true);

    private async Task<long> CreateTopicAsync()
    {
        var seed = await SeedAsync();
        await using var db = NewDb();
        var run = await db.Runs.SingleAsync(r => r.Id == seed.RunId);
        run.Status = RunStatus.Succeeded;
        run.FinishedAt = DateTime.UtcNow;
        db.Documents.Add(new Document { TopicId = seed.TopicId, Kind = DocumentKind.Description });
        await db.SaveChangesAsync();
        return seed.TopicId;
    }

    private static FetchedItem Item(string id, int minute = 0) =>
        new(id, "Material " + id, "https://example.com/" + id,
            new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc), Text, false);

    private static LlmResult Reply(AnalyzerResponse response)
    {
        var json = JsonSerializer.Serialize(response, JsonSerializerOptions.Web);
        return new(true, json, null, 12, "test-model", json, "stop");
    }

    private static LlmResult NewSection(string title = "Логика") => Reply(new AnalyzerResponse(
        true, true, "Добавлена информация.", [new AnalyzerClaim("c1", Text, Text, Text)], [],
        [new AnalyzerOperation(AnalyzerOperationKinds.AddSection, Text + " [[c1]]", title)]));

    private static LlmResult Irrelevant() => Reply(new AnalyzerResponse(true, false, "Не по теме.", [], [], []));
    private static LlmResult Rejected() => new(false, null, "length", 3, "test-model");
    private static LlmResult Unavailable() => new(false, null, "network", 0, "test-model");

    private async Task<RunResult> ExecuteAsync(long topicId, ILlmClient fake, FetchResult fetch, int? maxTokens = null, TimeProvider? clock = null)
    {
        await using var db = NewDb();
        var lifecycle = new RunLifecycle(db, TimeProvider.System);
        var runId = (await lifecycle.TryStartAsync(topicId, RunTrigger.Manual, Ct))!.Value;
        var context = new RunContext(runId, topicId, RunTrigger.Manual, 10);
        var fetcher = Substitute.For<ISourceFetcher>();
        fetcher.FetchAsync(Arg.Any<FetchRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(fetch));
        var sourceOptions = Options.Create(new SourcesOptions());
        var detectorOptions = Options.Create(new DetectorOptions());
        var judge = new SignificanceJudge(new DiffPlexTextDiffer(), new TextSimilarity(), detectorOptions);
        var collector = new CollectRunner(db,
            new Collector(_ => fetcher, sourceOptions, NullLogger<Collector>.Instance),
            new Parser(), new Detector(db, judge, detectorOptions, TimeProvider.System), sourceOptions, lifecycle);
        var files = new DescriptionFileStore(_root);
        var processor = new ChangeProcessor(db,
            new Analyzer(fake, new AnalyzerOutputContract(), new LlmProfile(0.2, 4096, 120), 24000, 16000),
            new Critic(new CriticOptions(), new DescriptionOptions()),
            new DescriptionWriter(new GesDelta.Storage.PostgresClaimIdAllocator(db), TimeProvider.System), judge,
            new LlmTraceStore(new LlmTraceOptions { Dir = Path.Combine(_root, "logs"), TraceLlm = true, RetainDays = 30 }, TimeProvider.System),
            Options.Create(new LlmOrchestrationOptions { MaxTokensPerRun = maxTokens }), NullLogger<ChangeProcessor>.Instance);
        var pipeline = new FixedRunPipeline(db, lifecycle, new DescriptionReader(db, files), collector, processor,
            new DescriptionCommitter(db, files, TimeProvider.System), Options.Create(new RunOptions()),
            clock ?? TimeProvider.System, NullLogger<FixedRunPipeline>.Instance);
        return await pipeline.ExecuteAsync(context, Ct);
    }

    private static AnalyzerRequest RequestAt(FakeLlmClient fake, int index)
    {
        var user = fake.Requests[index].User;
        return JsonSerializer.Deserialize<AnalyzerRequest>(user[user.IndexOf('{')..(user.LastIndexOf('}') + 1)], JsonSerializerOptions.Web)!;
    }

    [Test]
    public async Task RetryThenNextChange_SeesAcceptedClaims_AndCommitsOneVersion()
    {
        var topic = await CreateTopicAsync();
        var fake = new FakeLlmClient(Rejected(), NewSection(), NewSection("Применение"));
        var result = await ExecuteAsync(topic, fake, FetchResult.Success([Item("a", 2), Item("b", 1)]));
        Assert.That(result.Status, Is.EqualTo(RunStatus.Succeeded), result.Error);
        Assert.That(fake.CallCount, Is.EqualTo(3));
        Assert.That(RequestAt(fake, 1).Feedback!.Attempt, Is.EqualTo(2));
        Assert.That(RequestAt(fake, 2).ExistingClaims, Has.Count.EqualTo(1));
        Assert.That(RequestAt(fake, 2).Description.Sections, Has.Count.EqualTo(1));
        await using var db = NewDb();
        var changes = await db.Changes.Where(c => c.RunId == result.RunId).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(result.Stats.Done, Is.EqualTo(2));
            Assert.That(result.TokensUsed, Is.EqualTo(27));
            Assert.That(changes.All(c => c.Status == ChangeStatus.Done), Is.True);
            Assert.That(changes.Select(c => c.DoneAt).Distinct().Count(), Is.EqualTo(1));
            Assert.That(result.VersionNo, Is.EqualTo(1));
        });
        Assert.That(await db.DocumentVersions.CountAsync(v => v.RunId == result.RunId), Is.EqualTo(1));
        Assert.That(Directory.GetFiles(Path.Combine(_root, "logs"), "*.json", SearchOption.AllDirectories), Has.Length.EqualTo(3));
    }

    [Test]
    public async Task ThreeRejections_ThenIrrelevant_ContinuesWithoutVersion()
    {
        var topic = await CreateTopicAsync();
        var fake = new FakeLlmClient(Rejected(), Rejected(), Rejected(), Irrelevant());
        var result = await ExecuteAsync(topic, fake, FetchResult.Success([Item("a", 2), Item("b", 1)]));
        Assert.That(result.Status, Is.EqualTo(RunStatus.Succeeded), result.Error);
        Assert.That(result.Stats.AnalysisFailed, Is.EqualTo(1));
        Assert.That(result.Stats.Skipped, Is.EqualTo(1));
        Assert.That(result.Stats.Pending, Is.Zero);
        Assert.That(result.VersionNo, Is.Null);
        await using var db = NewDb();
        var statuses = await db.Changes.Where(c => c.RunId == result.RunId).OrderBy(c => c.Id).Select(c => c.Status).ToListAsync();
        Assert.That(statuses, Is.EqualTo(new[] { ChangeStatus.Failed, ChangeStatus.Skipped }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ModelUnavailableOrBudget_CommitAcceptedAndResumePending(bool budget)
    {
        var topic = await CreateTopicAsync();
        var data = FetchResult.Success([Item("a", 2), Item("b", 1)]);
        var fake = budget ? new FakeLlmClient(NewSection()) : new FakeLlmClient(NewSection(), Unavailable());
        var first = await ExecuteAsync(topic, fake, data, budget ? 12 : null);
        Assert.That(first.Status, Is.EqualTo(RunStatus.Succeeded), first.Error);
        Assert.That(first.Stats.Done, Is.EqualTo(1));
        Assert.That(first.Stats.Pending, Is.EqualTo(1));
        var next = new FakeLlmClient(NewSection("Применение"));
        var second = await ExecuteAsync(topic, next, data);
        Assert.That(second.Status, Is.EqualTo(RunStatus.Succeeded), second.Error);
        Assert.That(second.VersionNo, Is.EqualTo(2));
        Assert.That(second.Stats.Pending, Is.Zero);
        Assert.That(second.Stats.New, Is.Zero);
        Assert.That(RequestAt(next, 0).ExistingClaims, Has.Count.EqualTo(1));
        var noChangesFake = new FakeLlmClient();
        var third = await ExecuteAsync(topic, noChangesFake, data);
        Assert.That(third.Status, Is.EqualTo(RunStatus.NoChanges), third.Error);
        Assert.That(third.TokensUsed, Is.Zero);
        Assert.That(noChangesFake.CallCount, Is.Zero);
    }

    [Test]
    public async Task ConfirmOnly_ReferencesClaimAcceptedEarlierInSameRun()
    {
        var topic = await CreateTopicAsync();
        var client = Substitute.For<ILlmClient>();
        var calls = 0;
        client.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (++calls == 1)
                return Task.FromResult(NewSection());
            var user = call.Arg<LlmRequest>().User;
            var request = JsonSerializer.Deserialize<AnalyzerRequest>(
                user[user.IndexOf('{')..(user.LastIndexOf('}') + 1)], JsonSerializerOptions.Web)!;
            var id = request.ExistingClaims.Single().ClaimId;
            return Task.FromResult(Reply(new AnalyzerResponse(true, true, "Подтверждение.", [],
                [new AnalyzerConfirm(id, Text, Text)], [])));
        });
        var result = await ExecuteAsync(topic, client, FetchResult.Success([Item("a", 2), Item("b", 1)]));
        Assert.That(result.Status, Is.EqualTo(RunStatus.Succeeded), result.Error);
        Assert.That(result.Stats.Done, Is.EqualTo(1));
        Assert.That(result.Stats.ConfirmOnly, Is.EqualTo(1));
        Assert.That(result.Stats.Skipped, Is.EqualTo(1));
        Assert.That(result.Stats.Pending, Is.Zero);
        await using var db = NewDb();
        var claim = await db.Claims.SingleAsync(c => c.TopicId == topic);
        Assert.That(await db.ClaimEvidences.CountAsync(e => e.ClaimId == claim.Id), Is.EqualTo(2));
        var again = new FakeLlmClient(Reply(new AnalyzerResponse(true, true, "Ещё подтверждение.", [],
            [new AnalyzerConfirm(claim.Id, Text, Text)], [])));
        var second = await ExecuteAsync(topic, again, FetchResult.Success([Item("c")]));
        Assert.That(second.Status, Is.EqualTo(RunStatus.Succeeded), second.Error);
        Assert.That(second.VersionNo, Is.Null);
        Assert.That(second.Stats.ConfirmOnly, Is.EqualTo(1));
        Assert.That(await db.DocumentVersions.CountAsync(v => v.RunId == second.RunId), Is.Zero);
    }

    [Test]
    public async Task FileWriteFails_LeavesChangesPendingAndPersistsFailureStats()
    {
        var topic = await CreateTopicAsync();
        var parent = Path.Combine(_root, "documents", topic.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(parent);
        File.WriteAllText(Path.Combine(parent, "description"), "blocks directory creation");
        var result = await ExecuteAsync(topic, new FakeLlmClient(NewSection()), FetchResult.Success([Item("a")]));
        Assert.That(result.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(result.Error, Is.EqualTo("description_commit_failed"));
        Assert.That(result.Stats.Pending, Is.EqualTo(1));
        Assert.That(result.Stats.Done, Is.Zero);
        await using var db = NewDb();
        var run = await db.Runs.SingleAsync(r => r.Id == result.RunId);
        Assert.That(run.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(run.TokensUsed, Is.EqualTo(12));
        using var stats = JsonDocument.Parse(run.Stats);
        Assert.That(stats.RootElement.GetProperty("pending").GetInt32(), Is.EqualTo(1));
        Assert.That(await db.Claims.CountAsync(c => c.TopicId == topic), Is.Zero);
        Assert.That(await db.DocumentVersions.CountAsync(v => v.RunId == run.Id), Is.Zero);
        var pending = await db.Changes.AsNoTracking().SingleAsync(c => c.RunId == run.Id);
        Assert.That(pending.Status, Is.EqualTo(ChangeStatus.Pending));
        Assert.That(run.FinishedAt, Is.Not.Null);

        File.Delete(Path.Combine(parent, "description"));
        var retry = await ExecuteAsync(topic, new FakeLlmClient(NewSection()), FetchResult.Success([Item("a")]));
        Assert.That(retry.Status, Is.EqualTo(RunStatus.Succeeded), retry.Error);
        Assert.That(retry.VersionNo, Is.EqualTo(1));
        Assert.That(retry.Stats.Pending, Is.Zero);
        Assert.That(retry.Stats.New, Is.Zero);
        Assert.That(retry.Stats.Done, Is.EqualTo(1));
        await using var verify = NewDb();
        var restored = await verify.Changes.SingleAsync(c => c.Id == pending.Id);
        Assert.That(restored.Status, Is.EqualTo(ChangeStatus.Done));
        Assert.That(restored.RunId, Is.EqualTo(result.RunId), "Keep the original detection RunId.");
        Assert.That(restored.DoneAt, Is.Not.Null);
        Assert.That(await verify.DocumentVersions.CountAsync(v => v.RunId == retry.RunId), Is.EqualTo(1));
        Assert.That(await verify.Runs.Where(r => r.Id == result.RunId).Select(r => r.Status).SingleAsync(), Is.EqualTo(RunStatus.Failed));
    }

    private sealed class ManualDeadline : TimeProvider
    {
        private Action? _expire;

        public override ITimer CreateTimer(TimerCallback callback, object? state,
            TimeSpan dueTime, TimeSpan period)
        {
            _expire = () => callback(state);
            return TimeProvider.System.CreateTimer(callback, state,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void Expire() => (_expire ?? throw new InvalidOperationException("Timer not created."))();
    }

    [Test]
    public async Task RunTimeout_DiscardsAcceptedResults_LeavesAllChangesPending()
    {
        var topic = await CreateTopicAsync();
        var clock = new ManualDeadline();
        var client = Substitute.For<ILlmClient>();
        var calls = 0;
        client.CompleteAsync(Arg.Any<LlmRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (++calls == 1)
                return Task.FromResult(NewSection());
            clock.Expire();
            call.Arg<CancellationToken>().ThrowIfCancellationRequested();
            throw new InvalidOperationException("Timeout did not cancel the Run.");
        });
        var result = await ExecuteAsync(topic, client, FetchResult.Success([Item("a", 2), Item("b", 1)]), clock: clock);
        Assert.That(result.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(result.Error, Is.EqualTo("timeout"));
        Assert.That(result.Stats.Pending, Is.EqualTo(2));
        Assert.That(result.Stats.Done, Is.Zero);
        Assert.That(result.TokensUsed, Is.EqualTo(12));
        await using var db = NewDb();
        Assert.That(await db.Changes.CountAsync(c => c.RunId == result.RunId && c.Status == ChangeStatus.Pending), Is.EqualTo(2));
        Assert.That(await db.Claims.CountAsync(c => c.TopicId == topic), Is.Zero);
        Assert.That(await db.DocumentVersions.CountAsync(v => v.RunId == result.RunId), Is.Zero);
        Assert.That(await db.Runs.Where(r => r.Id == result.RunId).Select(r => r.Status).SingleAsync(), Is.EqualTo(RunStatus.Failed));
    }

    [Test]
    public async Task AllSourcesFail_WithOldPending_StillProcessesOldQueue()
    {
        var topic = await CreateTopicAsync();
        var first = await ExecuteAsync(topic, new FakeLlmClient(Unavailable()), FetchResult.Success([Item("a")]));
        Assert.That(first.Stats.Pending, Is.EqualTo(1));
        var next = await ExecuteAsync(topic, new FakeLlmClient(NewSection()), FetchResult.Failure(FetchFailureReason.Http404));
        Assert.That(next.Status, Is.EqualTo(RunStatus.Succeeded), next.Error);
        Assert.That(next.Stats.Pending, Is.Zero);
        Assert.That(next.Stats.Done, Is.EqualTo(1));
        Assert.That(next.VersionNo, Is.EqualTo(1));
    }

    [Test]
    public async Task AllSourcesFail_EmptyQueue_FailsWithoutCallingLlm()
    {
        var topic = await CreateTopicAsync();
        var fake = new FakeLlmClient();
        var result = await ExecuteAsync(topic, fake, FetchResult.Failure(FetchFailureReason.Http404));
        Assert.That(result.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(result.Error, Is.EqualTo("all sources failed"));
        Assert.That(fake.CallCount, Is.Zero);
    }
}
