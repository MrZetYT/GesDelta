using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Support;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

[TestFixture]
public class AnalysisPipelineTests : DbTestBase
{
    private string _root = null!;

    private const string FirstFact =
        "Нейросимвольные системы объединяют нейронные " +
        "сети и символические методы.";

    private const string SecondFact =
        "Символический модуль позволяет проверять " +
        "логические ограничения.";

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
    public async Task Pipeline_ThreeMaterials_CreatesOneVersion()
    {
        var seed = await SeedAsync();
        var ct = CancellationToken.None;

        await using var db = NewDb();

        db.Documents.Add(new Document
        {
            TopicId = seed.TopicId,
            Kind = DocumentKind.Description
        });

        await db.SaveChangesAsync(ct);

        var topic = await db.Topics.SingleAsync(
            t => t.Id == seed.TopicId, ct);

        var changes = new[]
        {
            await AddChangeAsync(seed, "first", FirstFact),
            await AddChangeAsync(seed, "second", SecondFact),
            await AddChangeAsync(seed, "third", FirstFact)
        };

        var fake = new PipelineLlmClient();

        var analyzer = new Analyzer(
            fake,
            new AnalyzerOutputContract(),
            new LlmProfile(0.2, 4096, 120),
            24000,
            16000);

        var critic = new Critic(
            new CriticOptions(),
            new DescriptionOptions());

        var writer = new DescriptionWriter(
            new PostgresClaimIdAllocator(db),
            TimeProvider.System);

        var store = new DescriptionFileStore(_root);

        var committer = new DescriptionCommitter(
            db,
            store,
            TimeProvider.System);

        var document = DescriptionDocument.Empty(topic.Name);

        var existingClaims =
            new List<AnalyzerExistingClaim>();

        var results =
            new List<DescriptionWriteResult>();

        fake.Enqueue(NewFactResponse(
            FirstFact,
            sectionId: null));

        var first = await AnalyzeAsync(
            changes[0],
            FirstFact);

        Assert.That(first.DescriptionChanged, Is.True);

        var firstClaimId = first.NewClaims.Single().Id;

        existingClaims.Add(new AnalyzerExistingClaim(
            firstClaimId,
            "архитектура",
            FirstFact));

        fake.Enqueue(NewFactResponse(
            SecondFact,
            sectionId: "архитектура"));

        var second = await AnalyzeAsync(
            changes[1],
            SecondFact);

        Assert.That(second.DescriptionChanged, Is.True);

        var secondClaimId = second.NewClaims.Single().Id;

        existingClaims.Add(new AnalyzerExistingClaim(
            secondClaimId,
            "архитектура",
            SecondFact));

        fake.Enqueue(new AnalyzerResponse(
            Ok: true,
            Relevant: true,
            Summary: "Подтверждён существующий факт.",
            Claims: [],
            Confirms:
            [
                new AnalyzerConfirm(
                    firstClaimId,
                    FirstFact,
                    FirstFact)
            ],
            Operations: []));

        var third = await AnalyzeAsync(
            changes[2],
            FirstFact);

        Assert.Multiple(() =>
        {
            Assert.That(third.ConfirmOnly, Is.True);

            Assert.That(
                third.DescriptionChanged,
                Is.False);

            Assert.That(third.NewClaims, Is.Empty);

            Assert.That(
                third.TargetStatus,
                Is.EqualTo(ChangeStatus.Skipped));
        });

        Assert.That(
            await db.Claims.CountAsync(
                c => c.TopicId == seed.TopicId, ct),
            Is.Zero);

        var version = await committer.CommitAsync(
            seed.RunId,
            expectedVersionNo: 0,
            results: results,
            statsJson:
                """{"analyzerCalls":3,"done":2,"skipped":1,"confirmOnly":1}""",
            tokensUsed: 300,
            ct);

        await using var verify = NewDb();

        var claims = await verify.Claims
            .Where(c => c.TopicId == seed.TopicId)
            .ToListAsync(ct);

        var claimIds = claims.Select(c => c.Id).ToArray();

        var evidence = await verify.ClaimEvidences
            .Where(e => claimIds.Contains(e.ClaimId))
            .ToListAsync(ct);

        var versions = await verify.DocumentVersions
            .Where(v => v.RunId == seed.RunId)
            .ToListAsync(ct);

        var run = await verify.Runs.SingleAsync(
            r => r.Id == seed.RunId, ct);

        var savedChangeIds = changes
            .Select(c => c.Id)
            .ToArray();

        var savedChanges = await verify.Changes
            .Where(c => savedChangeIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        var restored = await store.ReadAsync(
            version!.FilePath,
            version.FileHash,
            ct);

        Assert.Multiple(() =>
        {
            Assert.That(fake.Calls, Is.EqualTo(3));
            Assert.That(claims, Has.Count.EqualTo(2));
            Assert.That(evidence, Has.Count.EqualTo(3));
            Assert.That(versions, Has.Count.EqualTo(1));

            Assert.That(version.VersionNo, Is.EqualTo(1));

            Assert.That(
                run.Status,
                Is.EqualTo(RunStatus.Succeeded));

            Assert.That(run.TokensUsed, Is.EqualTo(300));

            Assert.That(
                savedChanges[changes[0].Id].Status,
                Is.EqualTo(ChangeStatus.Done));

            Assert.That(
                savedChanges[changes[1].Id].Status,
                Is.EqualTo(ChangeStatus.Done));

            Assert.That(
                savedChanges[changes[2].Id].Status,
                Is.EqualTo(ChangeStatus.Skipped));

            Assert.That(
                savedChanges[changes[2].Id].DoneAt,
                Is.Null);

            Assert.That(
                evidence.Count(e =>
                    e.ClaimId == firstClaimId),
                Is.EqualTo(2));

            Assert.That(
                restored.GetClaimIds(),
                Is.EquivalentTo(claimIds));

            Assert.That(
                restored.Sections,
                Has.Count.EqualTo(1));

            Assert.That(
                restored.Sections[0].Text,
                Is.EqualTo(
                    $"{FirstFact} [c:{firstClaimId}]\n\n" +
                    $"{SecondFact} [c:{secondClaimId}]"));

            Assert.That(
                Directory.GetFiles(
                    _root,
                    "*.md",
                    SearchOption.AllDirectories),
                Has.Length.EqualTo(1));
        });

        async Task<DescriptionWriteResult> AnalyzeAsync(
            Change change,
            string text)
        {
            var request = new AnalyzerRequest(
                ChangeId: change.Id,
                Topic: topic.Name,
                Kind: change.Kind,
                Material: new AnalyzerMaterial(
                    "Test material",
                    "https://example.com/material",
                    null),
                Text: text,
                TextIsFragment: false,
                Description: document.ToAnalyzerDescription(),
                ExistingClaims: existingClaims.ToArray(),
                Feedback: null);

            var attempt = await analyzer.AnalyzeAsync(
                request, ct);

            var verdict = critic.Validate(attempt);

            Assert.That(
                verdict.Ok,
                Is.True,
                verdict.Reason);

            var result = await writer.ApplyAsync(
                seed.TopicId,
                change,
                document,
                attempt,
                verdict,
                ct);

            document = result.Document;

            results.Add(result);

            return result;
        }
    }

    private static AnalyzerResponse NewFactResponse(
        string fact,
        string? sectionId) =>
        new(
            Ok: true,
            Relevant: true,
            Summary: "Добавлен новый факт.",
            Claims:
            [
                new AnalyzerClaim(
                    "c1",
                    fact,
                    fact,
                    fact)
            ],
            Confirms: [],
            Operations:
            [
                new AnalyzerOperation(
                    Op: sectionId is null
                        ? AnalyzerOperationKinds.AddSection
                        : AnalyzerOperationKinds.AppendToSection,
                    Content: fact + " [[c1]]",
                    Title: sectionId is null
                        ? "Архитектура"
                        : null,
                    SectionId: sectionId)
            ]);

    private async Task<Change> AddChangeAsync(
        Seed seed,
        string externalId,
        string text)
    {
        await using var db = NewDb();

        var now = DateTime.UtcNow;

        var material = new Material
        {
            SourceId = seed.SourceId,
            ExternalId = externalId,
            Title = externalId,
            Url = $"https://example.com/{externalId}",
            FirstSeenAt = now,
            LastSeenAt = now
        };

        var snapshot = new Snapshot
        {
            Material = material,
            RunId = seed.RunId,
            FetchedAt = now,
            RawText = text,
            CleanText = text,
            ContentHash = "test-" + externalId
        };

        var change = new Change
        {
            Material = material,
            NewSnapshot = snapshot,
            RunId = seed.RunId,
            Kind = ChangeKind.New,
            Status = ChangeStatus.Pending,
            CreatedAt = now
        };

        db.Changes.Add(change);
        await db.SaveChangesAsync();

        return change;
    }

    private sealed class PipelineLlmClient : ILlmClient
    {
        private readonly Queue<AnalyzerResponse> _responses =
            new();

        public int Calls { get; private set; }

        public void Enqueue(AnalyzerResponse response) =>
            _responses.Enqueue(response);

        public Task<LlmResult> CompleteAsync(
            LlmRequest request,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            Calls++;

            var json = JsonSerializer.Serialize(
                _responses.Dequeue(),
                new JsonSerializerOptions(
                    JsonSerializerDefaults.Web));

            return Task.FromResult(
                new LlmResult(
                    true,
                    json,
                    null,
                    100,
                    "pipeline-fake",
                    json,
                    "stop"));
        }
    }
}