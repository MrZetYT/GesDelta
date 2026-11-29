using GesDelta.Core;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionDocumentTests
{
    [Test]
    public void Empty_HasTopicAndNoSections()
    {
        var document = DescriptionDocument.Empty(
            "Гибридные системы");

        Assert.Multiple(() =>
        {
            Assert.That(
                document.Topic,
                Is.EqualTo("Гибридные системы"));

            Assert.That(document.IsEmpty, Is.True);
            Assert.That(document.Sections, Is.Empty);
            Assert.That(document.GetClaimIds(), Is.Empty);
        });
    }

    [Test]
    public void Section_ComputesSlugAndNormalizesText()
    {
        var section = new DescriptionSection(
            "Нейронные сети!",
            "\r\nПервый абзац.\r\n\r\nВторой.\r\n");

        Assert.Multiple(() =>
        {
            Assert.That(
                section.SectionId,
                Is.EqualTo("нейронные-сети"));

            Assert.That(
                section.Text,
                Is.EqualTo("Первый абзац.\n\nВторой."));
        });
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("!?")]
    [TestCase("Название\nраздела")]
    [TestCase("# Заголовок")]
    public void Section_InvalidTitle_IsRejected(string title)
    {
        Assert.Throws<ArgumentException>(
            () => new DescriptionSection(title, "Текст"));
    }

    [Test]
    public void Constructor_DuplicateSlug_IsRejected()
    {
        var sections = new[]
        {
            new DescriptionSection("Нейросети", "Текст 1"),
            new DescriptionSection("НЕЙРОСЕТИ!", "Текст 2")
        };

        Assert.Throws<ArgumentException>(
            () => new DescriptionDocument("Тема", sections));
    }

    [Test]
    public void Constructor_CopiesSourceCollection()
    {
        var sections = new List<DescriptionSection>
        {
            new("Первый", "Текст")
        };

        var document = new DescriptionDocument(
            "Тема", sections);

        sections.Clear();

        Assert.That(
            document.Sections,
            Has.Count.EqualTo(1));
    }

    [Test]
    public void FindSection_ReturnsSectionBySlug()
    {
        var section = new DescriptionSection(
            "Нейронные сети",
            "Текст.");

        var document = new DescriptionDocument(
            "Тема", [section]);

        Assert.Multiple(() =>
        {
            Assert.That(
                document.FindSection("нейронные-сети"),
                Is.SameAs(section));

            Assert.That(
                document.ContainsSection("нейронные-сети"),
                Is.True);

            Assert.That(
                document.FindSection("unknown"),
                Is.Null);

            Assert.That(
                document.ContainsSection("unknown"),
                Is.False);
        });
    }

    [Test]
    public void GetClaimIds_ReturnsDistinctIds()
    {
        var document = new DescriptionDocument(
            "Тема",
            [
                new DescriptionSection(
                    "Первый", "Факт. [c:42][c:43]"),

                new DescriptionSection(
                    "Второй", "Факт. [c:42][c:50]")
            ]);

        Assert.That(
            document.GetClaimIds(),
            Is.EqualTo(new long[] { 42, 43, 50 }));
    }

    [Test]
    public void ToAnalyzerDescription_PreservesContext()
    {
        var document = new DescriptionDocument(
            "Тема",
            [
                new DescriptionSection(
                    "Нейросети", "Факт. [c:42]")
            ]);

        var description = document.ToAnalyzerDescription();

        Assert.That(
            description.Sections,
            Has.Count.EqualTo(1));

        var section = description.Sections[0];

        Assert.Multiple(() =>
        {
            Assert.That(
                section.SectionId,
                Is.EqualTo("нейросети"));

            Assert.That(
                section.Title,
                Is.EqualTo("Нейросети"));

            Assert.That(
                section.Text,
                Is.EqualTo("Факт. [c:42]"));
        });
    }

    [Test]
    public void ExtractIds_PreservesOrderAndDuplicates()
    {
        var ids = ClaimMarkers.ExtractIds(
            "Факт. [c:42][c:43] Другой факт. [c:42]");

        Assert.That(
            ids,
            Is.EqualTo(new long[] { 42, 43, 42 }));
    }

    [TestCase("")]
    [TestCase("Обычный текст")]
    [TestCase("[[c1]]")]
    [TestCase("[c:abc]")]
    public void ExtractIds_WithoutStoredMarkers_ReturnsEmpty(
        string text)
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                ClaimMarkers.ExtractIds(text),
                Is.Empty);

            Assert.That(
                ClaimMarkers.ContainsStoredMarker(text),
                Is.False);
        });
    }

    [TestCase(1L)]
    [TestCase(42L)]
    [TestCase(long.MaxValue)]
    public void Format_AndExtract_AreConsistent(long id)
    {
        var marker = ClaimMarkers.Format(id);

        Assert.Multiple(() =>
        {
            Assert.That(
                ClaimMarkers.ExtractIds(marker),
                Is.EqualTo(new[] { id }));

            Assert.That(
                ClaimMarkers.ContainsStoredMarker(marker),
                Is.True);
        });
    }

    [TestCase("[c:0]")]
    [TestCase("[c:9223372036854775808]")]
    public void ExtractIds_InvalidNumericId_IsRejected(
        string text)
    {
        Assert.Throws<FormatException>(
            () => ClaimMarkers.ExtractIds(text));
    }

    [TestCase(0L)]
    [TestCase(-1L)]
    public void Format_InvalidId_IsRejected(long id)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ClaimMarkers.Format(id));
    }
}