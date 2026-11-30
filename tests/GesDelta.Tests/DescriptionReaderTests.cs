using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Tests.Support;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionReaderTests : DbTestBase
{
    private string _root = null!;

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
    public async Task Read_NoVersions_ReturnsEmptyDescription()
    {
        var seed = await SeedAsync();

        await using var db = NewDb();

        db.Documents.Add(new Document
        {
            TopicId = seed.TopicId,
            Kind = DocumentKind.Description
        });

        await db.SaveChangesAsync();

        var reader = new DescriptionReader(
            db,
            new DescriptionFileStore(_root));

        var result = await reader.ReadAsync(
            seed.TopicId, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Version, Is.Null);
            Assert.That(result.VersionNo, Is.Zero);
            Assert.That(result.Document.IsEmpty, Is.True);
            Assert.That(
                Directory.GetFiles(
                    _root, "*", SearchOption.AllDirectories),
                Is.Empty);
        });
    }

    [Test]
    public async Task Read_MultipleVersions_ReturnsLatest()
    {
        var seed = await SeedAsync();

        await using var db = NewDb();

        var document = new Document
        {
            TopicId = seed.TopicId,
            Kind = DocumentKind.Description
        };

        db.Documents.Add(document);

        await db.SaveChangesAsync();

        var topic = await db.Topics.FindAsync(seed.TopicId);

        var store = new DescriptionFileStore(_root);

        for (var versionNo = 1; versionNo <= 2; versionNo++)
        {
            var description = new DescriptionDocument(
                topic!.Name,
                [
                    new DescriptionSection(
                        "Раздел",
                        $"Версия {versionNo}. [c:42]")
                ]);

            var file = await store.WriteAsync(
                seed.TopicId,
                versionNo,
                description,
                CancellationToken.None);

            db.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = document.Id,
                RunId = seed.RunId,
                VersionNo = versionNo,
                FilePath = file.FilePath,
                FileHash = file.FileHash,
                CreatedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();

        var reader = new DescriptionReader(db, store);

        var result = await reader.ReadAsync(
            seed.TopicId,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.VersionNo, Is.EqualTo(2));
            Assert.That(
                result.Document.Sections[0].Text,
                Is.EqualTo("Версия 2. [c:42]"));
        });
    }

    [Test]
    public void Read_UnknownTopic_IsRejected()
    {
        using var db = NewDb();

        var reader = new DescriptionReader(
            db,
            new DescriptionFileStore(_root));

        Assert.ThrowsAsync<ArgumentException>(
            async () => await reader.ReadAsync(
                long.MaxValue,
                CancellationToken.None));
    }
    
    [Test]
    public async Task Read_MissingDocument_ReportsTopicId()
    {
        var seed = await SeedAsync();

        await using var db = NewDb();

        var reader = new DescriptionReader(
            db,
            new DescriptionFileStore(_root));

        var exception =
            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await reader.ReadAsync(
                    seed.TopicId,
                    CancellationToken.None));

        Assert.That(
            exception!.Message,
            Does.Contain(
                $"Description document is missing for topic {seed.TopicId}"));
    }
}