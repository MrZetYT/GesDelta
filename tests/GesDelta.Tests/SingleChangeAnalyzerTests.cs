using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Fakes;
using GesDelta.Tests.Support;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GesDelta.Tests;

[TestFixture]
public class SingleChangeAnalyzerTests : DbTestBase
{
    private string _root = null!;

    private const string OriginalText =
        "Нейросимвольная система объединяет нейронную " +
        "сеть с символическим модулем.";

    private const string AddedText =
        "Символический модуль проверяет логические " +
        "ограничения для результатов нейронной сети. " +
        "Проверка выполняется после этапа вывода " +
        "и позволяет выявлять нарушения заданных " +
        "правил предметной области. Результат проверки " +
        "используется для оценки допустимости решения.";

    [SetUp]
    public void CreateRoot()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "GesDelta.Tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteRoot()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Test]
    public async Task Analyze_Updated_UsesOnlyAddedFragments()
    {
        var seed = await SeedAsync();
        var ct = CancellationToken.None;

        long changeId;
        long snapshotId;

        await using (var setup = NewDb())
        {
            var now = DateTime.UtcNow;

            var run = await setup.Runs.SingleAsync(
                r => r.Id == seed.RunId, ct);

            run.Status = RunStatus.Succeeded;
            run.FinishedAt = now;

            setup.Documents.Add(new Document
            {
                TopicId = seed.TopicId,
                Kind = DocumentKind.Description
            });

            var material = new Material
            {
                SourceId = seed.SourceId,
                ExternalId = "updated-material",
                Title = "Updated material",
                Url = "https://example.com/updated",
                FirstSeenAt = now,
                LastSeenAt = now
            };

            var previous = new Snapshot
            {
                Material = material,
                RunId = seed.RunId,
                FetchedAt = now.AddMinutes(-1),
                RawText = OriginalText,
                CleanText = OriginalText,
                ContentHash = "previous"
            };

            var currentText =
                OriginalText + "\n\n" + AddedText;

            var current = new Snapshot
            {
                Material = material,
                RunId = seed.RunId,
                FetchedAt = now,
                RawText = currentText,
                CleanText = currentText,
                ContentHash = "current"
            };

            var change = new Change
            {
                RunId = seed.RunId,
                Material = material,
                PrevSnapshot = previous,
                NewSnapshot = current,
                Kind = ChangeKind.Updated,
                Status = ChangeStatus.Pending,
                CreatedAt = now
            };

            setup.Changes.Add(change);

            await setup.SaveChangesAsync(ct);

            changeId = change.Id;
            snapshotId = current.Id;
        }

        var response = new AnalyzerResponse(
            Ok: true,
            Relevant: true,
            Summary: "Добавлена проверка ограничений.",
            Claims:
            [
                new AnalyzerClaim(
                    "c1",
                    AddedText,
                    AddedText,
                    AddedText)
            ],
            Confirms: [],
            Operations:
            [
                new AnalyzerOperation(
                    Op: AnalyzerOperationKinds.AddSection,
                    Content: AddedText + " [[c1]]",
                    Title: "Проверка ограничений",
                    SectionId: null)
            ]);

        var json = JsonSerializer.Serialize(
            response,
            new JsonSerializerOptions(
                JsonSerializerDefaults.Web));

        var fake = new FakeLlmClient(
            new LlmResult(
                true,
                json,
                null,
                100,
                "test-model",
                json,
                "stop"));

        await using var db = NewDb();

        var store = new DescriptionFileStore(_root);

        var analyzer = new Analyzer(
            fake,
            new AnalyzerOutputContract(),
            new LlmProfile(0.2, 4096, 120),
            24000,
            16000);

        var traceStore = new LlmTraceStore(
            new LlmTraceOptions
            {
                Dir = Path.Combine(_root, "logs"),
                TraceLlm = true,
                RetainDays = 30
            },
            TimeProvider.System);

        var service = new SingleChangeAnalyzer(
            db,
            new DescriptionReader(db, store),
            analyzer,
            new Critic(
                new CriticOptions(),
                new DescriptionOptions()),
            new DescriptionWriter(
                new PostgresClaimIdAllocator(db),
                TimeProvider.System),
            new DescriptionCommitter(
                db,
                store,
                TimeProvider.System),
            new SignificanceJudge(
                new DiffPlexTextDiffer(),
                new TextSimilarity(),
                Options.Create(new DetectorOptions())),
            traceStore,
            TimeProvider.System,
            NullLogger<SingleChangeAnalyzer>.Instance);

        var result = await service.AnalyzeAsync(
            changeId, ct);

        Assert.That(fake.CallCount, Is.EqualTo(1));

        var user = fake.Requests.Single().User;

        var input = JsonSerializer.Deserialize<AnalyzerRequest>(
            user[user.IndexOf('{')..],
            new JsonSerializerOptions(
                JsonSerializerDefaults.Web))!;

        await using var verify = NewDb();

        var savedChange = await verify.Changes.SingleAsync(
            c => c.Id == changeId, ct);

        var claim = await verify.Claims.SingleAsync(
            c => c.CreatedByChangeId == changeId, ct);

        var evidence = await verify.ClaimEvidences.SingleAsync(
            e => e.ClaimId == claim.Id, ct);

        var runResult = await verify.Runs.SingleAsync(
            r => r.Id == result.RunId, ct);

        var restored = await new DescriptionReader(
                verify, store)
            .ReadAsync(seed.TopicId, ct);

        Assert.Multiple(() =>
        {
            Assert.That(input.Kind,
                Is.EqualTo(ChangeKind.Updated));

            Assert.That(input.TextIsFragment, Is.True);

            Assert.That(input.Text,
                Is.EqualTo(AddedText));

            Assert.That(input.Text,
                Does.Not.Contain(OriginalText));

            Assert.That(savedChange.Status,
                Is.EqualTo(ChangeStatus.Done));

            Assert.That(savedChange.DoneAt, Is.Not.Null);

            Assert.That(evidence.SnapshotId,
                Is.EqualTo(snapshotId));

            Assert.That(evidence.QuoteOriginal,
                Is.EqualTo(AddedText));

            Assert.That(restored.VersionNo,
                Is.EqualTo(1));

            Assert.That(restored.Document.GetClaimIds(),
                Is.EquivalentTo(new[] { claim.Id }));

            Assert.That(runResult.Status,
                Is.EqualTo(RunStatus.Succeeded));

            Assert.That(runResult.TokensUsed,
                Is.EqualTo(100));

            Assert.That(
                Directory.GetFiles(
                    Path.Combine(_root, "logs"),
                    "*.json",
                    SearchOption.AllDirectories),
                Has.Length.EqualTo(1));
        });
    }
}