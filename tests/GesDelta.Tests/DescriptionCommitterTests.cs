using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Support;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionCommitterTests : DbTestBase
{
    private const string ClaimText = "Нейросети распознают образы.";
    private const string Quote = "Neural networks recognize patterns.";

    private string _root = null!;

    [SetUp]
    public void CreateFileRoot()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "GesDelta.Tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteFileRoot()
    {
        Directory.Delete(_root, recursive: true);
    }

    private DescriptionCommitter CreateCommitter(
        GesDeltaDbContext db) =>
        new(db,
            new DescriptionFileStore(_root),
            TimeProvider.System);

    private async Task<Seed> PrepareAsync()
    {
        var seed = await SeedAsync();

        await using var db = NewDb();

        db.Documents.Add(new Document
        {
            TopicId = seed.TopicId,
            Kind = DocumentKind.Description
        });

        await db.SaveChangesAsync();

        return seed;
    }

    private async Task<Change> AddChangeAsync(
        Seed seed,
        string externalId)
    {
        await using var db = NewDb();

        var now = DateTime.UtcNow;

        var material = new Material
        {
            SourceId = seed.SourceId,
            ExternalId = externalId,
            Title = "Neural networks",
            Url = $"https://example.com/{externalId}",
            FirstSeenAt = now,
            LastSeenAt = now
        };

        var snapshot = new Snapshot
        {
            Material = material,
            RunId = seed.RunId,
            FetchedAt = now,
            RawText = Quote,
            CleanText = Quote,
            ContentHash = "test-hash"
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

    private static async Task<DescriptionWriteResult>
        CreateResultAsync(
            GesDeltaDbContext db,
            Seed seed,
            Change change)
    {
        var id = await new PostgresClaimIdAllocator(db)
            .ReserveAsync(CancellationToken.None);

        var claim = new Claim
        {
            Id = id,
            TopicId = seed.TopicId,
            CreatedByChangeId = change.Id,
            Text = ClaimText,
            CreatedAt = DateTime.UtcNow
        };

        var evidence = new ClaimEvidence
        {
            ClaimId = id,
            SnapshotId = change.NewSnapshotId,
            QuoteOriginal = Quote,
            QuoteRu = ClaimText
        };

        var document = new DescriptionDocument(
            "t",
            [
                new DescriptionSection(
                    "Нейросети",
                    $"{ClaimText} [c:{id}]")
            ]);

        return new DescriptionWriteResult(
            ChangeId: change.Id,
            Document: document,
            NewClaims: [claim],
            NewEvidence: [evidence],
            TargetStatus: ChangeStatus.Done,
            Summary: "Добавлен новый факт.",
            DescriptionChanged: true,
            ConfirmOnly: false);
    }

    private static DescriptionWriteResult CreateConfirmation(
        Change change,
        DescriptionDocument document,
        long claimId) =>
        new(
            ChangeId: change.Id,
            Document: document,
            NewClaims: [],
            NewEvidence:
            [
                new ClaimEvidence
                {
                    ClaimId = claimId,
                    SnapshotId = change.NewSnapshotId,
                    QuoteOriginal = Quote,
                    QuoteRu = ClaimText
                }
            ],
            TargetStatus: ChangeStatus.Skipped,
            Summary: "Подтверждён существующий факт.",
            DescriptionChanged: false,
            ConfirmOnly: true);

    [Test]
    public async Task Commit_PersistsAllDataAndClosesRun()
    {
        var seed = await PrepareAsync();

        var change = await AddChangeAsync(seed, "first");

        await using var db = NewDb();

        var result = await CreateResultAsync(
            db, seed, change);

        var version = await CreateCommitter(db).CommitAsync(
            seed.RunId,
            expectedVersionNo: 0,
            results: [result],
            statsJson: """{"done":1}""",
            tokensUsed: 100,
            CancellationToken.None);

        await using var verify = NewDb();

        var savedClaim = await verify.Claims.SingleAsync(
            c => c.Id == result.NewClaims[0].Id);

        var savedEvidence = await verify.ClaimEvidences
            .SingleAsync(e => e.ClaimId == savedClaim.Id);

        var savedChange = await verify.Changes.SingleAsync(
            c => c.Id == change.Id);

        var savedRun = await verify.Runs.SingleAsync(
            r => r.Id == seed.RunId);

        var savedVersion = await verify.DocumentVersions
            .SingleAsync(v => v.RunId == seed.RunId);

        Assert.Multiple(() =>
        {
            Assert.That(savedClaim.Text,
                Is.EqualTo(ClaimText));

            Assert.That(savedEvidence.SnapshotId,
                Is.EqualTo(change.NewSnapshotId));

            Assert.That(savedChange.Status,
                Is.EqualTo(ChangeStatus.Done));

            Assert.That(savedChange.Summary,
                Is.EqualTo(result.Summary));

            Assert.That(savedChange.DoneAt, Is.Not.Null);

            Assert.That(savedRun.Status,
                Is.EqualTo(RunStatus.Succeeded));

            Assert.That(savedRun.TokensUsed, Is.EqualTo(100));

            Assert.That(savedRun.FinishedAt,
                Is.EqualTo(savedChange.DoneAt));

            Assert.That(savedVersion.VersionNo, Is.EqualTo(1));

            Assert.That(savedVersion.Id,
                Is.EqualTo(version!.Id));

            Assert.That(
                File.Exists(Path.Combine(
                    _root, savedVersion.FilePath)),
                Is.True);
        });

        var markdown = await File.ReadAllTextAsync(
            Path.Combine(_root, savedVersion.FilePath));

        var restored = DescriptionMarkdown.Parse(markdown);

        Assert.That(restored.GetClaimIds(),
            Is.EqualTo(new[] { savedClaim.Id }));
    }

    [Test]
    public async Task Commit_ConfirmationOfNewClaimInSameRun()
    {
        var seed = await PrepareAsync();

        var firstChange = await AddChangeAsync(seed, "first");
        var secondChange = await AddChangeAsync(seed, "second");

        await using var db = NewDb();

        var first = await CreateResultAsync(
            db, seed, firstChange);

        var second = CreateConfirmation(
            secondChange,
            first.Document,
            first.NewClaims[0].Id);

        await CreateCommitter(db).CommitAsync(
            seed.RunId,
            0,
            [first, second],
            """{"done":1,"confirmOnly":1}""",
            200,
            CancellationToken.None);

        await using var verify = NewDb();

        var evidence = await verify.ClaimEvidences
            .Where(e => e.ClaimId == first.NewClaims[0].Id)
            .ToListAsync();

        var savedSecond = await verify.Changes.SingleAsync(
            c => c.Id == secondChange.Id);

        Assert.Multiple(() =>
        {
            Assert.That(evidence, Has.Count.EqualTo(2));

            Assert.That(
                evidence.Select(e => e.SnapshotId),
                Is.EquivalentTo(new[]
                {
                    firstChange.NewSnapshotId,
                    secondChange.NewSnapshotId
                }));

            Assert.That(savedSecond.Status,
                Is.EqualTo(ChangeStatus.Skipped));

            Assert.That(savedSecond.DoneAt, Is.Null);

            Assert.That(savedSecond.Summary,
                Is.EqualTo(second.Summary));
        });
    }

    [Test]
    public async Task Commit_ConfirmsOnly_DoesNotCreateVersion()
    {
        var seed = await PrepareAsync();

        var firstChange = await AddChangeAsync(seed, "first");

        await using var db = NewDb();

        var first = await CreateResultAsync(
            db, seed, firstChange);

        var committer = CreateCommitter(db);

        var firstVersion = await committer.CommitAsync(
            seed.RunId, 0, [first], "{}", 100,
            CancellationToken.None);

        var firstFile = Path.Combine(
            _root, firstVersion!.FilePath);

        var originalBytes =
            await File.ReadAllBytesAsync(firstFile);

        var nextRun = new Run
        {
            TopicId = seed.TopicId,
            Trigger = RunTrigger.Manual,
            Status = RunStatus.Running,
            StartedAt = DateTime.UtcNow
        };

        db.Runs.Add(nextRun);

        await db.SaveChangesAsync();

        var nextSeed = new Seed(
            seed.TopicId,
            seed.SourceId,
            nextRun.Id);

        var secondChange = await AddChangeAsync(
            nextSeed, "second");

        var second = CreateConfirmation(
            secondChange,
            first.Document,
            first.NewClaims[0].Id);

        var version = await committer.CommitAsync(
            nextRun.Id, 1, [second], "{}", 50,
            CancellationToken.None);

        await using var verify = NewDb();

        var versions = await verify.DocumentVersions
            .CountAsync(v =>
                v.DocumentId == firstVersion.DocumentId);

        var evidenceCount = await verify.ClaimEvidences
            .CountAsync(e =>
                e.ClaimId == first.NewClaims[0].Id);

        var savedRun = await verify.Runs.SingleAsync(
            r => r.Id == nextRun.Id);

        var savedChange = await verify.Changes.SingleAsync(
            c => c.Id == secondChange.Id);

        var currentBytes =
            await File.ReadAllBytesAsync(firstFile);

        Assert.Multiple(() =>
        {
            Assert.That(version, Is.Null);
            Assert.That(versions, Is.EqualTo(1));
            Assert.That(evidenceCount, Is.EqualTo(2));

            Assert.That(currentBytes,
                Is.EqualTo(originalBytes));

            Assert.That(savedRun.Status,
                Is.EqualTo(RunStatus.Succeeded));

            Assert.That(savedChange.Status,
                Is.EqualTo(ChangeStatus.Skipped));

            Assert.That(savedChange.DoneAt, Is.Null);
        });
    }

    [Test]
    public async Task Commit_DatabaseFailure_RollsBackAllData()
    {
        var seed = await PrepareAsync();

        var change = await AddChangeAsync(seed, "first");

        await using var db = NewDb();

        var result = await CreateResultAsync(
            db, seed, change);

        Assert.ThrowsAsync<DbUpdateException>(
            async () => await CreateCommitter(db).CommitAsync(
                seed.RunId,
                0,
                [result],
                "{invalid-json",
                100,
                CancellationToken.None));

        await using var verify = NewDb();

        var hasClaim = await verify.Claims.AnyAsync(
            c => c.Id == result.NewClaims[0].Id);

        var hasEvidence = await verify.ClaimEvidences.AnyAsync(
            e => e.SnapshotId == change.NewSnapshotId);

        var hasVersion = await verify.DocumentVersions.AnyAsync(
            v => v.RunId == seed.RunId);

        var savedChange = await verify.Changes.SingleAsync(
            c => c.Id == change.Id);

        var savedRun = await verify.Runs.SingleAsync(
            r => r.Id == seed.RunId);

        Assert.Multiple(() =>
        {
            Assert.That(hasClaim, Is.False);
            Assert.That(hasEvidence, Is.False);
            Assert.That(hasVersion, Is.False);

            Assert.That(savedChange.Status,
                Is.EqualTo(ChangeStatus.Pending));

            Assert.That(savedChange.DoneAt, Is.Null);
            Assert.That(savedChange.Summary, Is.Null);

            Assert.That(savedRun.Status,
                Is.EqualTo(RunStatus.Failed));

            Assert.That(savedRun.Error,
                Is.EqualTo("description_commit_failed"));

            Assert.That(savedRun.FinishedAt, Is.Not.Null);
        });

        var orphanPath = Path.Combine(
            _root,
            "documents",
            seed.TopicId.ToString(),
            "description",
            "v0001.md");

        Assert.That(File.Exists(orphanPath), Is.True);
    }

    [Test]
    public async Task Commit_UnknownMarker_DoesNotWriteFile()
    {
        var seed = await PrepareAsync();

        var change = await AddChangeAsync(seed, "first");

        await using var db = NewDb();

        var result = await CreateResultAsync(
            db, seed, change);

        result = result with
        {
            Document = new DescriptionDocument(
                "t",
                [
                    new DescriptionSection(
                        "Нейросети",
                        "Факт. [c:9223372036854775807]")
                ])
        };

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateCommitter(db).CommitAsync(
                seed.RunId, 0, [result], "{}", 100,
                CancellationToken.None));

        Assert.That(
            Directory.GetFiles(
                _root, "*.md", SearchOption.AllDirectories),
            Is.Empty);

        await using var verify = NewDb();

        var savedChange = await verify.Changes.SingleAsync(
            c => c.Id == change.Id);

        Assert.That(savedChange.Status,
            Is.EqualTo(ChangeStatus.Pending));
    }

    [Test]
    public async Task Commit_StaleVersion_IsRejected()
    {
        var seed = await PrepareAsync();

        var change = await AddChangeAsync(seed, "first");

        await using var db = NewDb();

        var result = await CreateResultAsync(
            db, seed, change);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateCommitter(db).CommitAsync(
                seed.RunId,
                expectedVersionNo: 1,
                results: [result],
                statsJson: "{}",
                tokensUsed: 100,
                CancellationToken.None));

        Assert.That(
            Directory.GetFiles(
                _root, "*.md", SearchOption.AllDirectories),
            Is.Empty);
    }
}