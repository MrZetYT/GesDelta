using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class LlmResponseCleanerTests
{
    [TestCase(null, "")]
    [TestCase("", "")]
    [TestCase("   ", "")]
    [TestCase("{}", "{}")]
    [TestCase("  {\"ok\":true}  ", "{\"ok\":true}")]
    [TestCase("```json\n{\"ok\":true}\n```", "{\"ok\":true}")]
    [TestCase("```\n{\"ok\":true}\n```", "{\"ok\":true}")]
    [TestCase("```JSON\r\n{}\r\n```", "{}")]
    [TestCase("<think>Reasoning</think>\n{}", "{}")]
    [TestCase("<think>\nLine 1\nLine 2\n</think>\n{}", "{}")]
    [TestCase("<THINK>Reasoning</THINK>\n{}", "{}")]
    [TestCase("Here is the result:\n{}\nDone.", "{}")]
    [TestCase(
        "<think>Reasoning</think>\n```json\n{}\n```",
        "{}")]
    public void CleanJson_RemovesExternalMarkup(
        string? input,
        string expected)
    {
        Assert.That(
            LlmResponseCleaner.CleanJson(input),
            Is.EqualTo(expected));
    }

    [Test]
    public void CleanJson_PreservesNestedObjects()
    {
        const string json =
            "{\"result\":{\"ok\":true}}";

        Assert.That(
            LlmResponseCleaner.CleanJson(json),
            Is.EqualTo(json));
    }

    [Test]
    public void CleanJson_DoesNotRepairIncompleteJson()
    {
        const string input = "{\"ok\":";

        Assert.That(
            LlmResponseCleaner.CleanJson(input),
            Is.EqualTo(input));
    }

    [Test]
    public void CleanJson_PreservesNonJsonText()
    {
        const string input = "No valid result";

        Assert.That(
            LlmResponseCleaner.CleanJson(input),
            Is.EqualTo(input));
    }

    [Test]
    public void CleanJson_IsIdempotent()
    {
        const string raw = """
            <think>Reasoning</think>
            ```json
            {"ok":true}
            ```
            """;

        var once = LlmResponseCleaner.CleanJson(raw);
        var twice = LlmResponseCleaner.CleanJson(once);

        Assert.That(twice, Is.EqualTo(once));
    }
}
