using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    [Test]
    public async Task Facade_DescriptionReadsOnlyCommittedVersion_UsingIndependentScope()
    {
        var seed = await SeedAsync();
        await using var writer = NewDb();
        var document = new Document { TopicId = seed.TopicId, Kind = DocumentKind.Description };
        writer.Documents.Add(document);
        await writer.SaveChangesAsync();
        var topic = await writer.Topics.FindAsync(seed.TopicId);
        var store = new DescriptionFileStore(_root);
        await using var provider = CreateDescriptionProvider(store);
        IMonitoringService service = new MonitoringService(writer, null!,
            provider.GetRequiredService<IServiceScopeFactory>());

        // No committed version yet, even though the Description document already exists.
        var empty = await service.GetDescriptionAsync(seed.TopicId, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(empty.VersionNo, Is.Null);
            Assert.That(empty.Document.Topic, Is.EqualTo(topic!.Name));
            Assert.That(empty.Document.IsEmpty, Is.True);
        });

        await AddVersionAsync(1);
        var first = await service.GetDescriptionAsync(seed.TopicId, CancellationToken.None);
        Assert.That(first.VersionNo, Is.EqualTo(1));
        Assert.That(first.Document.Sections.Single().Text, Is.EqualTo("Версия 1. [c:42]"));

        // The file is on disk but its database row is not committed yet. The UI must
        // continue to see v0001 even if the writer's context is currently saving v0002.
        await using var tx = await writer.Database.BeginTransactionAsync();
        await AddVersionAsync(2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var beforeCommit = await service.GetDescriptionAsync(seed.TopicId, timeout.Token);
        Assert.That(beforeCommit.VersionNo, Is.EqualTo(1));
        await tx.CommitAsync(timeout.Token);
        var afterCommit = await service.GetDescriptionAsync(seed.TopicId, timeout.Token);
        Assert.Multiple(() =>
        {
            Assert.That(afterCommit.VersionNo, Is.EqualTo(2));
            Assert.That(afterCommit.Document.Sections.Single().Text, Is.EqualTo("Версия 2. [c:42]"));
            Assert.That(first.Document.Sections.Single().Text, Is.EqualTo("Версия 1. [c:42]"));
        });

        async Task AddVersionAsync(int versionNo)
        {
            var description = new DescriptionDocument(topic!.Name,
                [new DescriptionSection("Раздел", $"Версия {versionNo}. [c:42]")]);
            var file = await store.WriteAsync(seed.TopicId, versionNo, description, CancellationToken.None);
            writer.DocumentVersions.Add(new DocumentVersion
            {
                DocumentId = document.Id, RunId = seed.RunId, VersionNo = versionNo,
                FilePath = file.FilePath, FileHash = file.FileHash, CreatedAt = DateTime.UtcNow
            });
            await writer.SaveChangesAsync();
        }
    }

    [Test]
    public async Task Facade_Description_RejectsUnknownTopic_InvalidId_AndHonorsCancellation()
    {
        await using var provider = CreateDescriptionProvider(new DescriptionFileStore(_root));
        IMonitoringService service = new MonitoringService(null!, null!,
            provider.GetRequiredService<IServiceScopeFactory>());
        Assert.ThrowsAsync<ArgumentException>(() => service.GetDescriptionAsync(long.MaxValue, CancellationToken.None));
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetDescriptionAsync(0, CancellationToken.None));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.CatchAsync<OperationCanceledException>(() => service.GetDescriptionAsync(1, cancelled.Token));
    }

    private ServiceProvider CreateDescriptionProvider(DescriptionFileStore store) =>
        new ServiceCollection()
            .AddScoped<GesDeltaDbContext>(_ => NewDb())
            .AddSingleton(store)
            .AddScoped<DescriptionReader>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
}
