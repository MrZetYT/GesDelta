using System.Globalization;
using System.Text.RegularExpressions;

namespace GesDelta.Agents;

public static partial class QaParsePrompt
{
    private static readonly Lazy<(string Text, int Version)> Resource =
        new(Load);

    public static string Text =>
        Resource.Value.Text;

    public static int Version =>
        Resource.Value.Version;

    private static (string Text, int Version) Load()
    {
        const string resourceName =
            "GesDelta.Prompts.qa_parse.md";

        using var stream = typeof(QaParsePrompt)
                               .Assembly
                               .GetManifestResourceStream(resourceName)
                           ?? throw new InvalidOperationException(
                               $"Embedded prompt not found: {resourceName}");

        using var reader = new StreamReader(stream);

        var text = reader.ReadToEnd();

        var firstLine = text
            .Split('\n', 2)[0]
            .Trim();

        var match = VersionRegex().Match(firstLine);

        if (!match.Success ||
            !int.TryParse(
                match.Groups[1].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var version) ||
            version <= 0)
        {
            throw new InvalidOperationException(
                "QA parse prompt has an invalid version.");
        }

        var bodyStart = text.IndexOf('\n');

        if (bodyStart < 0)
        {
            throw new InvalidOperationException(
                "QA parse prompt body is missing.");
        }

        var body = text[(bodyStart + 1)..].Trim();

        if (body.Length == 0)
        {
            throw new InvalidOperationException(
                "QA parse prompt body is empty.");
        }

        return (body, version);
    }

    [GeneratedRegex(@"^<!-- version: ([0-9]+) -->$")]
    private static partial Regex VersionRegex();
}
