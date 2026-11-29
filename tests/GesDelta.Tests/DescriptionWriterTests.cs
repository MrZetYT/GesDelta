using GesDelta.Agents;
using GesDelta.Core;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionWriterTests
{
    private const long TopicId = 7;
    private const long ChangeId = 123;
    private const long SnapshotId = 456;

    private const string Topic =
        "Искусственный интеллект";

    private const string Quote =
        "Neural networks recognize patterns.";

    private const string ClaimText =
        "Нейросети распознают образы.";

    private static readonly DateTimeOffset Now =
        new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private static DescriptionWriter CreateWriter(
        IClaimIdAllocator allocator) =>
        new(allocator, new FixedTimeProvider());

    private static Change CreateChange(
        long changeId = ChangeId,
        long snapshotId = SnapshotId) =>
        new()
        {
            Id = changeId,
            NewSnapshotId = snapshotId,
            Kind = ChangeKind.New,
            Status = ChangeStatus.Pending,
            CreatedAt = Now.UtcDateTime
        };

    private static AnalyzerResponse CreateResponse() =>
        new(
            Ok: true,
            Relevant: true,
            Summary: "Добавлены сведения о нейросетях.",
            Claims:
            [
                new AnalyzerClaim(
                    "c1",
                    ClaimText,
                    Quote,
                    ClaimText)
            ],
            Confirms: [],
            Operations:
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AddSection,
                    ClaimText + " [[c1]]",
                    Title: "Нейросети")
            ]);

    private static AnalyzerAttemptResult CreateAttempt(
        AnalyzerResponse response,
        DescriptionDocument document,
        IReadOnlyList<AnalyzerExistingClaim>? existingClaims = null,
        long changeId = ChangeId)
    {
        var request = new AnalyzerRequest(
            ChangeId: changeId,
            Topic: document.Topic,
            Kind: ChangeKind.New,
            Material: new AnalyzerMaterial(
                "Neural networks",
                "https://example.com/article",
                null),
            Text: Quote,
            TextIsFragment: false,
            Description: document.ToAnalyzerDescription(),
            ExistingClaims: existingClaims ?? [],
            Feedback: null);

        return new AnalyzerAttemptResult(
            EffectiveRequest: request,
            Request: new LlmRequest(
                "system",
                "user",
                null,
                new LlmProfile(0.2, 2000, 120)),
            Completion: new LlmResult(
                true, "{}", null, 100, "fake"),
            Parsed: AnalyzerParseResult.Success(response),
            PromptVersion: 2,
            TextTruncated: false,
            DescriptionOverLimit: false);
    }

    [Test]
    public async Task Apply_NewSection_CreatesClaimAndEvidence()
    {
        var allocator = new TestClaimIdAllocator();
        var writer = CreateWriter(allocator);

        var document = DescriptionDocument.Empty(Topic);
        var response = CreateResponse();
        var change = CreateChange();

        var result = await writer.ApplyAsync(
            TopicId,
            change,
            document,
            CreateAttempt(response, document),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.ChangeId, Is.EqualTo(ChangeId));

            Assert.That(result.DescriptionChanged, Is.True);
            Assert.That(result.ConfirmOnly, Is.False);
            Assert.That(result.TargetStatus,
                Is.EqualTo(ChangeStatus.Done));

            Assert.That(result.NewClaims, Has.Count.EqualTo(1));
            Assert.That(result.NewEvidence, Has.Count.EqualTo(1));

            Assert.That(result.Document.Sections,
                Has.Count.EqualTo(1));

            Assert.That(result.Document.Sections[0].SectionId,
                Is.EqualTo("нейросети"));

            Assert.That(result.Document.Sections[0].Text,
                Is.EqualTo(ClaimText + " [c:42]"));

            Assert.That(result.Summary,
                Is.EqualTo(response.Summary));

            Assert.That(allocator.Calls, Is.EqualTo(1));

            Assert.That(document.IsEmpty, Is.True);
            Assert.That(change.Status,
                Is.EqualTo(ChangeStatus.Pending));
            Assert.That(change.DoneAt, Is.Null);
        });

        var claim = result.NewClaims[0];
        var evidence = result.NewEvidence[0];

        Assert.Multiple(() =>
        {
            Assert.That(claim.Id, Is.EqualTo(42L));
            Assert.That(claim.TopicId, Is.EqualTo(TopicId));
            Assert.That(claim.CreatedByChangeId,
                Is.EqualTo(ChangeId));
            Assert.That(claim.Text, Is.EqualTo(ClaimText));
            Assert.That(claim.CreatedAt,
                Is.EqualTo(Now.UtcDateTime));

            Assert.That(evidence.ClaimId, Is.EqualTo(claim.Id));
            Assert.That(evidence.SnapshotId,
                Is.EqualTo(SnapshotId));
            Assert.That(evidence.QuoteOriginal, Is.EqualTo(Quote));
            Assert.That(evidence.QuoteRu, Is.EqualTo(ClaimText));
        });
    }

    [Test]
    public async Task Apply_Append_PreservesPreviousContent()
    {
        var document = new DescriptionDocument(
            Topic,
            [
                new DescriptionSection(
                    "Нейросети",
                    "Существующий факт. [c:12]"),

                new DescriptionSection(
                    "Робототехника",
                    "Другой факт. [c:15]")
            ]);

        var response = CreateResponse() with
        {
            Operations =
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AppendToSection,
                    ClaimText + " [[c1]]",
                    SectionId: "нейросети")
            ]
        };

        var existingClaims = new AnalyzerExistingClaim[]
        {
            new(12, "нейросети", "Существующий факт."),
            new(15, "робототехника", "Другой факт.")
        };

        var writer = CreateWriter(
            new TestClaimIdAllocator());

        var result = await writer.ApplyAsync(
            TopicId,
            CreateChange(),
            document,
            CreateAttempt(response, document, existingClaims),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Document.Sections,
                Has.Count.EqualTo(2));

            Assert.That(result.Document.Sections[0].Text,
                Is.EqualTo(
                    "Существующий факт. [c:12]\n\n" +
                    ClaimText + " [c:42]"));

            Assert.That(result.Document.Sections[1],
                Is.EqualTo(document.Sections[1]));

            Assert.That(document.Sections[0].Text,
                Is.EqualTo("Существующий факт. [c:12]"));

            Assert.That(result.Document.GetClaimIds(),
                Is.EquivalentTo(new long[] { 12, 15, 42 }));
        });
    }

    [Test]
    public async Task Apply_MultipleClaims_ReplacesAllMarkers()
    {
        var document = DescriptionDocument.Empty(Topic);

        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0],

                new AnalyzerClaim(
                    "c2",
                    "Второй факт.",
                    Quote,
                    ClaimText)
            ],
            Operations =
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AddSection,
                    "Первый факт. [[c1]][[c2]]\n\n" +
                    "Второй факт. [[c1]]",
                    Title: "Нейросети")
            ]
        };

        var allocator = new TestClaimIdAllocator();

        var result = await CreateWriter(allocator).ApplyAsync(
            TopicId,
            CreateChange(),
            document,
            CreateAttempt(response, document),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.NewClaims.Select(c => c.Id),
                Is.EqualTo(new long[] { 42, 43 }));

            Assert.That(result.NewEvidence,
                Has.Count.EqualTo(2));

            Assert.That(result.Document.Sections[0].Text,
                Is.EqualTo(
                    "Первый факт. [c:42][c:43]\n\n" +
                    "Второй факт. [c:42]"));

            Assert.That(allocator.Calls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Apply_ConfirmsOnly_DoesNotChangeDescription()
    {
        var document = new DescriptionDocument(
            Topic,
            [
                new DescriptionSection(
                    "Нейросети",
                    ClaimText + " [c:12]")
            ]);

        var response = CreateResponse() with
        {
            Claims = [],
            Operations = [],
            Confirms =
            [
                new AnalyzerConfirm(
                    12, Quote, ClaimText)
            ]
        };

        var existingClaims = new AnalyzerExistingClaim[]
        {
            new(12, "нейросети", ClaimText)
        };

        var allocator = new TestClaimIdAllocator();

        var result = await CreateWriter(allocator).ApplyAsync(
            TopicId,
            CreateChange(),
            document,
            CreateAttempt(response, document, existingClaims),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.TargetStatus,
                Is.EqualTo(ChangeStatus.Skipped));

            Assert.That(result.ConfirmOnly, Is.True);
            Assert.That(result.DescriptionChanged, Is.False);
            Assert.That(result.Document, Is.SameAs(document));
            Assert.That(result.NewClaims, Is.Empty);
            Assert.That(result.NewEvidence, Has.Count.EqualTo(1));
            Assert.That(result.NewEvidence[0].ClaimId,
                Is.EqualTo(12L));
            Assert.That(result.Summary,
                Is.EqualTo(response.Summary));

            Assert.That(allocator.Calls, Is.Zero);
        });
    }

    [Test]
    public async Task Apply_ConfirmsClaimFromSameRun()
    {
        var allocator = new TestClaimIdAllocator();
        var writer = CreateWriter(allocator);

        var document = DescriptionDocument.Empty(Topic);

        var first = await writer.ApplyAsync(
            TopicId,
            CreateChange(),
            document,
            CreateAttempt(CreateResponse(), document),
            CriticResult.Accepted,
            CancellationToken.None);

        var existingClaims = new AnalyzerExistingClaim[]
        {
            new(
                first.NewClaims[0].Id,
                first.Document.Sections[0].SectionId,
                first.NewClaims[0].Text)
        };

        var secondResponse = CreateResponse() with
        {
            Claims = [],
            Operations = [],
            Confirms =
            [
                new AnalyzerConfirm(42, Quote, ClaimText)
            ]
        };

        var second = await writer.ApplyAsync(
            TopicId,
            CreateChange(124, 457),
            first.Document,
            CreateAttempt(
                secondResponse,
                first.Document,
                existingClaims,
                changeId: 124),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(second.NewClaims, Is.Empty);
            Assert.That(second.NewEvidence, Has.Count.EqualTo(1));
            Assert.That(second.NewEvidence[0].ClaimId,
                Is.EqualTo(first.NewClaims[0].Id));
            Assert.That(second.NewEvidence[0].SnapshotId,
                Is.EqualTo(457L));

            Assert.That(second.ConfirmOnly, Is.True);
            Assert.That(second.Document,
                Is.SameAs(first.Document));

            Assert.That(allocator.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Apply_Irrelevant_DoesNotReserveIds()
    {
        var document = DescriptionDocument.Empty(Topic);

        var response = CreateResponse() with
        {
            Relevant = false,
            Claims = [],
            Confirms = [],
            Operations = []
        };

        var allocator = new TestClaimIdAllocator();

        var result = await CreateWriter(allocator).ApplyAsync(
            TopicId,
            CreateChange(),
            document,
            CreateAttempt(response, document),
            CriticResult.Accepted,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.TargetStatus,
                Is.EqualTo(ChangeStatus.Skipped));

            Assert.That(result.ConfirmOnly, Is.False);
            Assert.That(result.DescriptionChanged, Is.False);
            Assert.That(result.NewClaims, Is.Empty);
            Assert.That(result.NewEvidence, Is.Empty);
            Assert.That(result.Document, Is.SameAs(document));
            Assert.That(allocator.Calls, Is.Zero);
        });
    }

    [Test]
    public void Apply_RejectedResponse_DoesNotReserveIds()
    {
        var document = DescriptionDocument.Empty(Topic);
        var allocator = new TestClaimIdAllocator();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(),
                document,
                CreateAttempt(CreateResponse(), document),
                CriticResult.Rejected(
                    "Invalid response.", "Try again."),
                CancellationToken.None));

        Assert.That(allocator.Calls, Is.Zero);
    }

    [Test]
    public void Apply_ResponseForAnotherChange_IsRejected()
    {
        var document = DescriptionDocument.Empty(Topic);
        var allocator = new TestClaimIdAllocator();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(999),
                document,
                CreateAttempt(CreateResponse(), document),
                CriticResult.Accepted,
                CancellationToken.None));

        Assert.That(allocator.Calls, Is.Zero);
    }

    [Test]
    public void Apply_StaleDescription_IsRejected()
    {
        var original = DescriptionDocument.Empty(Topic);

        var updated = new DescriptionDocument(
            Topic,
            [
                new DescriptionSection(
                    "Другой раздел",
                    "Факт. [c:12]")
            ]);

        var allocator = new TestClaimIdAllocator();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(),
                updated,
                CreateAttempt(CreateResponse(), original),
                CriticResult.Accepted,
                CancellationToken.None));

        Assert.That(allocator.Calls, Is.Zero);
    }

    [Test]
    public void Apply_UnknownMarker_LeavesOriginalUnchanged()
    {
        var document = DescriptionDocument.Empty(Topic);
        var allocator = new TestClaimIdAllocator();

        var response = CreateResponse() with
        {
            Operations =
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AddSection,
                    "Факт. [[c999]]",
                    Title: "Нейросети")
            ]
        };

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(),
                document,
                CreateAttempt(response, document),
                CriticResult.Accepted,
                CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(document.IsEmpty, Is.True);

            Assert.That(allocator.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public void Apply_UnknownExistingClaim_IsRejected()
    {
        var document = new DescriptionDocument(
            Topic,
            [
                new DescriptionSection(
                    "Существующий раздел",
                    "Факт. [c:999]")
            ]);

        var allocator = new TestClaimIdAllocator();

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(),
                document,
                CreateAttempt(CreateResponse(), document),
                CriticResult.Accepted,
                CancellationToken.None));
    }

    [Test]
    public async Task Apply_ResultCanBeRenderedAndParsed()
    {
        var document = DescriptionDocument.Empty(Topic);

        var result = await CreateWriter(
            new TestClaimIdAllocator()).ApplyAsync(
                TopicId,
                CreateChange(),
                document,
                CreateAttempt(CreateResponse(), document),
                CriticResult.Accepted,
                CancellationToken.None);

        var markdown = DescriptionMarkdown.Render(
            result.Document);

        var restored = DescriptionMarkdown.Parse(markdown);

        Assert.Multiple(() =>
        {
            Assert.That(restored.Topic, Is.EqualTo(Topic));

            Assert.That(restored.Sections,
                Is.EqualTo(result.Document.Sections));

            Assert.That(restored.GetClaimIds(),
                Is.EqualTo(new long[] { 42 }));

            Assert.That(markdown,
                Does.Not.Contain("[[c1]]"));
        });
    }

    [Test]
    public void Apply_Cancelled_DoesNotReserveIds()
    {
        var document = DescriptionDocument.Empty(Topic);
        var allocator = new TestClaimIdAllocator();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await CreateWriter(allocator).ApplyAsync(
                TopicId,
                CreateChange(),
                document,
                CreateAttempt(CreateResponse(), document),
                CriticResult.Accepted,
                cts.Token));

        Assert.That(allocator.Calls, Is.Zero);
    }

    private sealed class TestClaimIdAllocator
        : IClaimIdAllocator
    {
        private long _nextId = 42;

        public int Calls { get; private set; }

        public Task<long> ReserveAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            Calls++;

            return Task.FromResult(_nextId++);
        }
    }
    
    [Test]
    public void ReplaceLocalMarkers_HandlesSimilarReferences()
    {
        var ids = new Dictionary<string, long>
        {
            ["c1"] = 42,
            ["c10"] = 99
        };

        var result = ClaimMarkers.ReplaceLocalMarkers(
            "[[c1]][[c10]][[c1]]",
            ids);

        Assert.That(result,
            Is.EqualTo("[c:42][c:99][c:42]"));
    }

    [Test]
    public void ReplaceLocalMarkers_UnknownReference_Throws()
    {
        var ids = new Dictionary<string, long>
        {
            ["c1"] = 42
        };

        Assert.Throws<InvalidOperationException>(
            () => ClaimMarkers.ReplaceLocalMarkers(
                "[[c2]]", ids));
    }

    [Test]
    public void ReplaceLocalMarkers_PreservesStoredMarkers()
    {
        var ids = new Dictionary<string, long>
        {
            ["c1"] = 42
        };

        var result = ClaimMarkers.ReplaceLocalMarkers(
            "Старый факт. [c:12] Новый факт. [[c1]]",
            ids);

        Assert.That(result,
            Is.EqualTo("Старый факт. [c:12] Новый факт. [c:42]"));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}