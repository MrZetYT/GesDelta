using System.Text;
using GesDelta.Core.Models;
using Markdig;
using Markdig.Syntax;

namespace GesDelta.Tools;

public static class DescriptionMarkdown
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().Build();

    public static DescriptionDocument Parse(string markdown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markdown);

        var source = markdown
            .TrimStart('\uFEFF')
            .ReplaceLineEndings("\n");

        if (!source.StartsWith("# ", StringComparison.Ordinal))
        {
            throw new FormatException(
                "Description must start with a topic heading.");
        }

        var syntax = Markdown.Parse(source, Pipeline);

        var headings = syntax
            .OfType<HeadingBlock>()
            .ToArray();

        if (headings.Length == 0 ||
            headings[0].Level != 1 ||
            headings[0].Span.Start != 0)
        {
            throw new FormatException(
                "Description must start with a level-one heading.");
        }

        if (syntax.OfType<ContainerBlock>()
            .Any(ContainsHeading))
        {
            throw new FormatException(
                "Nested headings are not allowed.");
        }

        var topicHeading = headings[0];

        var topic = ReadHeading(
            source, topicHeading, "# ");

        var topicEnd = FindLineEnd(
            source, topicHeading.Span.Start);

        var firstSectionStart = headings.Length > 1
            ? headings[1].Span.Start
            : source.Length;

        if (!string.IsNullOrWhiteSpace(
                source[topicEnd..firstSectionStart]))
        {
            throw new FormatException(
                "Content outside sections is not allowed.");
        }

        var sections = new List<DescriptionSection>();

        for (var i = 1; i < headings.Length; i++)
        {
            var heading = headings[i];

            if (heading.Level != 2)
            {
                throw new FormatException(
                    "Only level-two section headings are allowed.");
            }

            var title = ReadHeading(
                source, heading, "## ");

            var contentStart = FindLineEnd(
                source, heading.Span.Start);

            var contentEnd = i + 1 < headings.Length
                ? headings[i + 1].Span.Start
                : source.Length;

            var content = source[contentStart..contentEnd];

            try
            {
                sections.Add(
                    new DescriptionSection(title, content));
            }
            catch (ArgumentException exception)
            {
                throw new FormatException(
                    $"Invalid section heading: {title}",
                    exception);
            }
        }

        try
        {
            return new DescriptionDocument(topic, sections);
        }
        catch (ArgumentException exception)
        {
            throw new FormatException(
                "Invalid Description structure.",
                exception);
        }
    }

    public static string Render(DescriptionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var builder = new StringBuilder();

        builder
            .Append("# ")
            .Append(document.Topic)
            .Append('\n');

        foreach (var section in document.Sections)
        {
            builder
                .Append('\n')
                .Append("## ")
                .Append(section.Title)
                .Append('\n');

            if (section.Text.Length > 0)
            {
                builder
                    .Append('\n')
                    .Append(section.Text)
                    .Append('\n');
            }
        }

        var markdown = builder.ToString();

        // Проверяем, что сформированный Markdown сохраняет
        // исходную структуру документа.
        var restored = Parse(markdown);

        if (restored.Topic != document.Topic ||
            !restored.Sections.SequenceEqual(document.Sections))
        {
            throw new FormatException(
                "Rendering changed the Description structure.");
        }

        return markdown;
    }

    private static string ReadHeading(
        string source,
        HeadingBlock heading,
        string prefix)
    {
        var start = heading.Span.Start;
        var end = FindLineEnd(source, start);

        var line = source[start..end];

        if (heading.IsSetext ||
            (start > 0 && source[start - 1] != '\n') ||
            !line.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"Expected heading prefix: {prefix}");
        }

        var title = line[prefix.Length..].Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new FormatException(
                "Heading must not be empty.");
        }

        return title;
    }

    private static int FindLineEnd(string source, int start)
    {
        var end = source.IndexOf('\n', start);

        return end < 0 ? source.Length : end;
    }

    private static bool ContainsHeading(ContainerBlock container)
    {
        foreach (var block in container)
        {
            if (block is HeadingBlock)
            {
                return true;
            }

            if (block is ContainerBlock nested &&
                ContainsHeading(nested))
            {
                return true;
            }
        }

        return false;
    }
}