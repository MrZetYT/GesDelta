using System.Text.RegularExpressions;

namespace GesDelta.Tools;

public static partial class LlmResponseCleaner
{
    public static string CleanJson(string? rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            return string.Empty;

        var text = ThinkBlockRegex()
            .Replace(rawResponse, string.Empty)
            .Trim();

        text = OpeningFenceRegex()
            .Replace(text, string.Empty);

        text = ClosingFenceRegex()
            .Replace(text, string.Empty)
            .Trim();

        var firstBrace = text.IndexOf('{');
        var lastBrace = text.LastIndexOf('}');

        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            text = text[firstBrace..(lastBrace + 1)];
        }

        return text.Trim();
    }

    [GeneratedRegex(
        @"<think\b[^>]*>.*?</think\s*>",
        RegexOptions.IgnoreCase |
        RegexOptions.Singleline)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(
        @"\A```(?:json)?[ \t]*(?:\r?\n)?",
        RegexOptions.IgnoreCase)]
    private static partial Regex OpeningFenceRegex();

    [GeneratedRegex(@"(?:\r?\n)?```[ \t]*\z")]
    private static partial Regex ClosingFenceRegex();
}