using System.Security.Cryptography;
using GesDelta.Core.Models;
using GesDelta.Tools;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionFileStoreTests
{
    private string _root = null!;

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

    private static DescriptionDocument CreateDocument(
        string text = "Факт. [c:42]") =>
        new("Тема",
        [
            new DescriptionSection("Раздел", text)
        ]);

    [Test]
    public async Task Write_CreatesExpectedFile()
    {
        var store = new DescriptionFileStore(_root);

        var info = await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);

        var fullPath = Path.Combine(_root, info.FilePath);

        Assert.Multiple(() =>
        {
            Assert.That(info.FilePath,
                Is.EqualTo(
                    "documents/7/description/v0001.md"));

            Assert.That(File.Exists(fullPath), Is.True);
        });

        var markdown = await File.ReadAllTextAsync(fullPath);

        Assert.That(markdown,
            Is.EqualTo(
                "# Тема\n\n## Раздел\n\nФакт. [c:42]\n"));
    }

    [Test]
    public async Task Write_HashMatchesActualFileBytes()
    {
        var store = new DescriptionFileStore(_root);

        var info = await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);

        var bytes = await File.ReadAllBytesAsync(
            Path.Combine(_root, info.FilePath));

        var expectedHash = Convert.ToHexStringLower(
            SHA256.HashData(bytes));

        Assert.Multiple(() =>
        {
            Assert.That(info.FileHash,
                Is.EqualTo(expectedHash));

            Assert.That(
                bytes.Take(3),
                Is.Not.EqualTo(
                    new byte[] { 0xEF, 0xBB, 0xBF }));
        });
    }

    [Test]
    public async Task Write_NewVersion_PreservesPreviousFile()
    {
        var store = new DescriptionFileStore(_root);

        var first = await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);

        var original = await File.ReadAllBytesAsync(
            Path.Combine(_root, first.FilePath));

        var second = await store.WriteAsync(
            7, 2,
            CreateDocument(
                "Факт. [c:42]\n\nНовый факт. [c:43]"),
            CancellationToken.None);

        var restored = await File.ReadAllBytesAsync(
            Path.Combine(_root, first.FilePath));

        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.EqualTo(original));

            Assert.That(second.FilePath,
                Does.EndWith("v0002.md"));

            Assert.That(second.FileHash,
                Is.Not.EqualTo(first.FileHash));
        });
    }

    [Test]
    public async Task Write_OrphanFile_CanBeOverwritten()
    {
        var store = new DescriptionFileStore(_root);

        var first = await store.WriteAsync(
            7, 1, CreateDocument("Старый факт. [c:42]"),
            CancellationToken.None);

        var second = await store.WriteAsync(
            7, 1, CreateDocument("Новый факт. [c:43]"),
            CancellationToken.None);

        var markdown = await File.ReadAllTextAsync(
            Path.Combine(_root, second.FilePath));

        Assert.Multiple(() =>
        {
            Assert.That(second.FilePath,
                Is.EqualTo(first.FilePath));

            Assert.That(markdown,
                Does.Contain("Новый факт. [c:43]"));

            Assert.That(markdown,
                Does.Not.Contain("Старый факт."));
        });
    }

    [Test]
    public async Task Write_DoesNotLeaveTemporaryFiles()
    {
        var store = new DescriptionFileStore(_root);

        await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);

        var temporaryFiles = Directory.GetFiles(
            _root, "*.tmp", SearchOption.AllDirectories);

        Assert.That(temporaryFiles, Is.Empty);
    }

    [Test]
    public void Write_Cancelled_DoesNotCreateFile()
    {
        var store = new DescriptionFileStore(_root);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await store.WriteAsync(
                7, 1, CreateDocument(), cts.Token));

        Assert.That(
            Directory.GetFiles(
                _root, "*", SearchOption.AllDirectories),
            Is.Empty);
    }
    
    [Test]
    public async Task Read_RestoresWrittenDocument()
    {
        var store = new DescriptionFileStore(_root);
        var original = CreateDocument();

        var info = await store.WriteAsync(
            7, 1, original, CancellationToken.None);

        var restored = await store.ReadAsync(
            info.FilePath,
            info.FileHash,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(restored.Topic, Is.EqualTo(original.Topic));
            Assert.That(restored.Sections, Is.EqualTo(original.Sections));
        });
    }

    [Test]
    public async Task Read_ModifiedValidFile_ReturnsDocument()
    {
        var store = new DescriptionFileStore(_root);

        var info = await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);

        await File.AppendAllTextAsync(
            Path.Combine(_root, info.FilePath),
            "\nДополнительный факт. [c:42]\n");

        var restored = await store.ReadAsync(
            info.FilePath,
            info.FileHash,
            CancellationToken.None);

        Assert.That(
            restored.Sections[0].Text,
            Does.Contain("Дополнительный факт."));
    }

    [Test]
    public void Read_PathOutsideRoot_IsRejected()
    {
        var store = new DescriptionFileStore(_root);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await store.ReadAsync(
                "../outside.md",
                "hash",
                CancellationToken.None));
    }

    [Test]
    public void Read_MissingFile_IsRejected()
    {
        var store = new DescriptionFileStore(_root);

        Assert.ThrowsAsync<FileNotFoundException>(
            async () => await store.ReadAsync(
                "missing.md",
                "hash",
                CancellationToken.None));
    }
    
    [Test]
    public async Task Read_HashMismatch_LogsWarning()
    {
        var store = new DescriptionFileStore(_root);
        var logger = Substitute.For<ILogger>();
    
        var info = await store.WriteAsync(
            7, 1, CreateDocument(),
            CancellationToken.None);
    
        await File.AppendAllTextAsync(
            Path.Combine(_root, info.FilePath),
            "\nДополнительный факт. [c:42]\n");
    
        var document = await store.ReadAsync(
            info.FilePath,
            info.FileHash,
            CancellationToken.None,
            logger);
    
        var warnings = logger.ReceivedCalls()
            .Where(call =>
                call.GetMethodInfo().Name == "Log")
            .Where(call =>
                Equals(
                    call.GetArguments()[0],
                    LogLevel.Warning))
            .ToArray();
    
        Assert.Multiple(() =>
        {
            Assert.That(warnings, Has.Length.EqualTo(1));
    
            Assert.That(
                warnings.Single().GetArguments()[2]?.ToString(),
                Does.Contain("Description hash mismatch"));
    
            Assert.That(
                document.Sections[0].Text,
                Does.Contain("Дополнительный факт."));
        });
    }
}