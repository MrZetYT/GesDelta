using GesDelta.Core.Models;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class DescriptionMarkdownTests
{
    private const string Example = """
        # Гибридные интеллектуальные системы

        ## Нейросимвольный подход

        Нейросимвольные системы сочетают обучаемые представления
        и логический вывод. [c:12]

        Такой подход применяют в объяснимом ИИ. [c:12][c:15]

        ## Применение в робототехнике

        Гибридные системы используют для планирования. [c:21]
        """;

    [Test]
    public void Parse_Example_RestoresTopicAndSections()
    {
        var document = DescriptionMarkdown.Parse(Example);

        Assert.Multiple(() =>
        {
            Assert.That(
                document.Topic,
                Is.EqualTo("Гибридные интеллектуальные системы"));

            Assert.That(
                document.Sections,
                Has.Count.EqualTo(2));

            Assert.That(
                document.Sections[0].SectionId,
                Is.EqualTo("нейросимвольный-подход"));

            Assert.That(
                document.Sections[1].SectionId,
                Is.EqualTo("применение-в-робототехнике"));

            Assert.That(
                document.GetClaimIds(),
                Is.EqualTo(new long[] { 12, 15, 21 }));
        });
    }

    [Test]
    public void Parse_PreservesParagraphsAndMarkdown()
    {
        const string markdown = """
            # Тема

            ## Раздел

            Первый **жирный** текст. [c:42]

            Второй *курсивный* текст. [c:43]

            - Первый элемент
            - Второй элемент
            """;

        var document = DescriptionMarkdown.Parse(markdown);

        const string expected = """
            Первый **жирный** текст. [c:42]

            Второй *курсивный* текст. [c:43]

            - Первый элемент
            - Второй элемент
            """;

        Assert.That(
            document.Sections[0].Text,
            Is.EqualTo(expected.ReplaceLineEndings("\n")));
    }

    [Test]
    public void Parse_HeadingInsideCode_IsNotSection()
    {
        const string markdown = """
            # Тема

            ## Примеры

            ```python
            ## Комментарий
            print("Hello")
            ```

            Пример программы. [c:42]
            """;

        var document = DescriptionMarkdown.Parse(markdown);

        Assert.Multiple(() =>
        {
            Assert.That(
                document.Sections,
                Has.Count.EqualTo(1));

            Assert.That(
                document.Sections[0].Text,
                Does.Contain("## Комментарий"));
        });
    }

    [Test]
    public void Parse_WindowsLineEndings_AreNormalized()
    {
        var markdown = Example.ReplaceLineEndings("\r\n");

        var document = DescriptionMarkdown.Parse(markdown);

        Assert.That(
            document.Sections[0].Text,
            Does.Not.Contain("\r"));
    }

    [Test]
    public void Parse_WithBom_IsSupported()
    {
        var document = DescriptionMarkdown.Parse(
            "\uFEFF" + Example);

        Assert.That(
            document.Sections,
            Has.Count.EqualTo(2));
    }

    [Test]
    public void Parse_OnlyTopic_ReturnsEmptyDocument()
    {
        var document = DescriptionMarkdown.Parse("# Тема\n");

        Assert.Multiple(() =>
        {
            Assert.That(
                document.Topic,
                Is.EqualTo("Тема"));

            Assert.That(document.IsEmpty, Is.True);
        });
    }

    [TestCase("")]
    [TestCase("  ")]
    public void Parse_EmptyMarkdown_IsRejected(string markdown)
    {
        Assert.Throws<ArgumentException>(
            () => DescriptionMarkdown.Parse(markdown));
    }

    [TestCase("Просто текст")]
    [TestCase("## Раздел\n\nТекст")]
    [TestCase("# Тема\n\nТекст вне раздела")]
    [TestCase("# Тема\n\n# Вторая тема")]
    [TestCase("# Тема\n\n### Раздел")]
    [TestCase("# Тема\n\n## !!!\n\nТекст")]
    [TestCase("# Тема\n\n## AI\n\nТекст\n\n## AI!")]
    [TestCase("# Тема\n\nРаздел\n------\n\nТекст")]
    [TestCase("# Тема\n\n## Раздел\n\n> ## Вложенный")]
    [TestCase("# Тема\n\n## Раздел #")]
    public void Parse_InvalidStructure_IsRejected(
        string markdown)
    {
        Assert.Throws<FormatException>(
            () => DescriptionMarkdown.Parse(markdown));
    }

    [Test]
    public void Render_CreatesCanonicalMarkdown()
    {
        var document = new DescriptionDocument(
            "Тема",
            [
                new DescriptionSection(
                    "Нейросети",
                    "Первый факт. [c:42]"),

                new DescriptionSection(
                    "Робототехника",
                    "Второй факт. [c:43]")
            ]);

        const string expected = """
            # Тема

            ## Нейросети

            Первый факт. [c:42]

            ## Робототехника

            Второй факт. [c:43]
            """;

        Assert.That(
            DescriptionMarkdown.Render(document),
            Is.EqualTo(
                expected.ReplaceLineEndings("\n") + "\n"));
    }

    [Test]
    public void Render_EmptyDocument_ContainsOnlyTopic()
    {
        var document = DescriptionDocument.Empty("Тема");

        Assert.That(
            DescriptionMarkdown.Render(document),
            Is.EqualTo("# Тема\n"));
    }

    [Test]
    public void Render_ContentWithUnexpectedHeading_IsRejected()
    {
        var document = new DescriptionDocument(
            "Тема",
            [
                new DescriptionSection(
                    "Раздел",
                    "Текст. [c:42]\n\n## Лишний раздел")
            ]);

        Assert.Throws<FormatException>(
            () => DescriptionMarkdown.Render(document));
    }

    [Test]
    public void RoundTrip_PreservesDocument()
    {
        var original = DescriptionMarkdown.Parse(Example);

        var markdown = DescriptionMarkdown.Render(original);

        var restored = DescriptionMarkdown.Parse(markdown);

        Assert.Multiple(() =>
        {
            Assert.That(
                restored.Topic,
                Is.EqualTo(original.Topic));

            Assert.That(
                restored.Sections,
                Is.EqualTo(original.Sections));

            Assert.That(
                restored.GetClaimIds(),
                Is.EqualTo(original.GetClaimIds()));
        });
    }

    [Test]
    public void Render_AfterRoundTrip_IsStable()
    {
        var document = DescriptionMarkdown.Parse(Example);

        var first = DescriptionMarkdown.Render(document);

        var second = DescriptionMarkdown.Render(
            DescriptionMarkdown.Parse(first));

        Assert.That(second, Is.EqualTo(first));
    }
}