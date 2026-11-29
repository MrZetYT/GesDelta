using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class AnalyzerResponseParserTests
{
    private const string ValidJson = """
        {
          "ok": true,
          "relevant": true,
          "summary": "Новые сведения.",
          "claims": [
            {
              "ref": "c1",
              "text": "Новый факт.",
              "quote": "A new fact.",
              "quoteRu": "Новый факт."
            }
          ],
          "confirms": [],
          "operations": [
            {
              "op": "add_section",
              "title": "Новый раздел",
              "content": "Новый факт. [[c1]]"
            }
          ]
        }
        """;

    [Test]
    public void Parse_ValidResponse_ReturnsSuccess()
    {
        var result = AnalyzerResponseParser.Parse(ValidJson);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Rejection, Is.Null);
            Assert.That(result.Error, Is.Null);
            Assert.That(
                result.Response!.Claims,
                Has.Count.EqualTo(1));
            Assert.That(
                result.Response.Claims[0].Ref,
                Is.EqualTo("c1"));
        });
    }

    [Test]
    public void Parse_ValidRejection_ReturnsRejection()
    {
        const string json = """
            {
              "ok": false,
              "reason": "Insufficient context.",
              "retryHint": "Provide more text."
            }
            """;

        var result = AnalyzerResponseParser.Parse(json);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Response, Is.Null);
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Rejection, Is.Not.Null);
            Assert.That(
                result.Rejection!.Reason,
                Is.EqualTo("Insufficient context."));
            Assert.That(
                result.Rejection.RetryHint,
                Is.EqualTo("Provide more text."));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("{broken")]
    [TestCase("[]")]
    [TestCase("null")]
    [TestCase("{}")]
    [TestCase("""{"ok":"true"}""")]
    public void Parse_InvalidInput_ReturnsError(string? json)
    {
        AssertInvalid(json);
    }

    [TestCase(
        "\"relevant\": true,",
        "")]
    [TestCase(
        "\"confirms\": [],",
        "")]
    [TestCase(
        "\"summary\": \"Новые сведения.\"",
        "\"summary\": null")]
    [TestCase(
        "\"confirms\": []",
        "\"confirms\": null")]
    [TestCase(
        "\"confirms\": []",
        "\"confirms\": [null]")]
    [TestCase(
        "\"confirms\": []",
        "\"confirms\": {}")]
    [TestCase(
        "\"confirms\": []",
        "\"confirms\": [{\"claimId\":\"42\","
        + "\"quote\":\"Original\","
        + "\"quoteRu\":\"Перевод\"}]")]
    [TestCase(
        "\"ok\": true",
        "\"ok\": true, \"unknown\": 1")]
    [TestCase(
        "\"ok\": true",
        "\"ok\": true, \"ok\": true")]
    [TestCase(
        "\"quoteRu\": \"Новый факт.\"",
        "\"quoteRu\": null")]
    [TestCase(
        "\"relevant\": true",
        "\"Relevant\": true")]
    public void Parse_InvalidStructure_ReturnsError(
        string original,
        string replacement)
    {
        var json = ValidJson.Replace(
            original, replacement);

        AssertInvalid(json);
    }

    [TestCase("""{"ok":false}""")]
    [TestCase("""
        {
          "ok":false,
          "reason":"",
          "retryHint":"Try again."
        }
        """)]
    [TestCase("""
        {
          "ok":false,
          "reason":"Rejected.",
          "retryHint":null
        }
        """)]
    public void Parse_InvalidRejection_ReturnsError(string json)
    {
        AssertInvalid(json);
    }

    [Test]
    public void Parse_ExplicitNullableField_ReturnsSuccess()
    {
        var json = ValidJson.Replace(
            "\"title\": \"Новый раздел\"",
            "\"title\": \"Новый раздел\", \"sectionId\": null");

        var result = AnalyzerResponseParser.Parse(json);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(
                result.Response!.Operations[0].SectionId,
                Is.Null);
        });
    }

    [Test]
    public void Parse_UnknownOperation_LeavesValidationToCritic()
    {
        var json = ValidJson.Replace(
            "add_section", "delete_section");

        var result = AnalyzerResponseParser.Parse(json);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(
                result.Response!.Operations[0].Op,
                Is.EqualTo("delete_section"));
        });
    }

    private static void AssertInvalid(string? json)
    {
        var result = AnalyzerResponseParser.Parse(json);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Response, Is.Null);
            Assert.That(result.Rejection, Is.Null);
            Assert.That(result.Error, Is.Not.Null.And.Not.Empty);
        });
    }
}