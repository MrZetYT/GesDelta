using System.Text.Json;
using System.Text.Json.Serialization;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public class AnalyzerResponseTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition =
                JsonIgnoreCondition.WhenWritingNull
        };

    private const string ResponseJson = """
        {
          "ok": true,
          "relevant": true,
          "summary": "Получены новые сведения о нейросетях.",
          "claims": [
            {
              "ref": "c1",
              "text": "Нейросети распознают образы.",
              "quote": "Neural networks recognize patterns.",
              "quoteRu": "Нейросети распознают образы."
            },
            {
              "ref": "c2",
              "text": "Нейросети обучаются на данных.",
              "quote": "Neural networks learn from data.",
              "quoteRu": "Нейросети обучаются на данных."
            }
          ],
          "confirms": [
            {
              "claimId": 42,
              "quote": "Training requires data.",
              "quoteRu": "Для обучения необходимы данные."
            }
          ],
          "operations": [
            {
              "op": "add_section",
              "title": "Нейросети",
              "content": "Нейросети распознают образы. [[c1]]"
            },
            {
              "op": "append_to_section",
              "sectionId": "training",
              "content": "Нейросети обучаются на данных. [[c2]]"
            }
          ]
        }
        """;

    [Test]
    public void Deserialize_Response_MatchesDocumentedContract()
    {
        var response = JsonSerializer
            .Deserialize<AnalyzerResponse>(
                ResponseJson, JsonOptions)!;

        Assert.Multiple(() =>
        {
            Assert.That(response.Ok, Is.True);
            Assert.That(response.Relevant, Is.True);
            Assert.That(response.Summary, Is.Not.Empty);

            Assert.That(response.Claims, Has.Count.EqualTo(2));
            Assert.That(response.Confirms, Has.Count.EqualTo(1));
            Assert.That(response.Operations, Has.Count.EqualTo(2));

            Assert.That(response.Claims[0].Ref, Is.EqualTo("c1"));
            Assert.That(
                response.Claims[0].Text,
                Is.EqualTo("Нейросети распознают образы."));
            Assert.That(
                response.Claims[0].Quote,
                Is.EqualTo("Neural networks recognize patterns."));
            Assert.That(
                response.Claims[0].QuoteRu,
                Is.EqualTo("Нейросети распознают образы."));

            Assert.That(
                response.Confirms[0].ClaimId,
                Is.EqualTo(42L));
            Assert.That(
                response.Confirms[0].Quote,
                Is.EqualTo("Training requires data."));
            Assert.That(
                response.Confirms[0].QuoteRu,
                Is.EqualTo("Для обучения необходимы данные."));
        });
    }

    [Test]
    public void Deserialize_Operations_PreservesSpecificFields()
    {
        var response = JsonSerializer
            .Deserialize<AnalyzerResponse>(
                ResponseJson, JsonOptions)!;

        var add = response.Operations[0];
        var append = response.Operations[1];

        Assert.Multiple(() =>
        {
            Assert.That(
                add.Op,
                Is.EqualTo(AnalyzerOperationKinds.AddSection));
            Assert.That(add.Title, Is.EqualTo("Нейросети"));
            Assert.That(add.SectionId, Is.Null);
            Assert.That(add.Content, Does.Contain("[[c1]]"));

            Assert.That(
                append.Op,
                Is.EqualTo(AnalyzerOperationKinds.AppendToSection));
            Assert.That(append.Title, Is.Null);
            Assert.That(append.SectionId, Is.EqualTo("training"));
            Assert.That(append.Content, Does.Contain("[[c2]]"));
        });
    }

    [Test]
    public void Deserialize_IrrelevantResponse_HasEmptyCollections()
    {
        const string json = """
            {
              "ok": true,
              "relevant": false,
              "summary": "Материал не относится к теме.",
              "claims": [],
              "confirms": [],
              "operations": []
            }
            """;

        var response = JsonSerializer
            .Deserialize<AnalyzerResponse>(
                json, JsonOptions)!;

        Assert.Multiple(() =>
        {
            Assert.That(response.Ok, Is.True);
            Assert.That(response.Relevant, Is.False);
            Assert.That(response.Claims, Is.Empty);
            Assert.That(response.Confirms, Is.Empty);
            Assert.That(response.Operations, Is.Empty);
        });
    }

    [Test]
    public void Deserialize_ConfirmsOnly_PreservesEvidence()
    {
        const string json = """
            {
              "ok": true,
              "relevant": true,
              "summary": "Подтверждено существующее утверждение.",
              "claims": [],
              "confirms": [
                {
                  "claimId": 42,
                  "quote": "Training requires data.",
                  "quoteRu": "Для обучения необходимы данные."
                }
              ],
              "operations": []
            }
            """;

        var response = JsonSerializer
            .Deserialize<AnalyzerResponse>(
                json, JsonOptions)!;

        Assert.Multiple(() =>
        {
            Assert.That(response.Ok, Is.True);
            Assert.That(response.Relevant, Is.True);
            Assert.That(response.Claims, Is.Empty);
            Assert.That(response.Operations, Is.Empty);
            Assert.That(response.Confirms, Has.Count.EqualTo(1));
            Assert.That(
                response.Confirms[0].ClaimId,
                Is.EqualTo(42L));
        });
    }

    [Test]
    public void Serialize_Response_UsesDocumentedFieldNames()
    {
        var response = JsonSerializer
            .Deserialize<AnalyzerResponse>(
                ResponseJson, JsonOptions)!;

        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(response, JsonOptions));

        var root = document.RootElement;
        var claim = root.GetProperty("claims")[0];
        var confirm = root.GetProperty("confirms")[0];
        var add = root.GetProperty("operations")[0];
        var append = root.GetProperty("operations")[1];

        Assert.Multiple(() =>
        {
            Assert.That(
                root.EnumerateObject().Count(),
                Is.EqualTo(6));

            Assert.That(
                claim.GetProperty("ref").GetString(),
                Is.EqualTo("c1"));

            Assert.That(
                claim.GetProperty("quoteRu").GetString(),
                Is.EqualTo(response.Claims[0].QuoteRu));

            Assert.That(
                confirm.GetProperty("claimId").GetInt64(),
                Is.EqualTo(42L));

            Assert.That(
                add.TryGetProperty("sectionId", out _),
                Is.False);

            Assert.That(
                append.TryGetProperty("title", out _),
                Is.False);
        });
    }

    [Test]
    public void Deserialize_UnknownOperation_PreservesValue()
    {
        const string json = """
            {
              "op": "delete_section",
              "sectionId": "training",
              "content": ""
            }
            """;

        var operation = JsonSerializer
            .Deserialize<AnalyzerOperation>(
                json, JsonOptions)!;

        Assert.That(operation.Op, Is.EqualTo("delete_section"));
    }

    [Test]
    public void Deserialize_Rejection_PreservesFeedback()
    {
        const string json = """
            {
              "ok": false,
              "reason": "Quote not found.",
              "retryHint": "Use an exact quote."
            }
            """;

        var rejection = JsonSerializer
            .Deserialize<AnalyzerRejection>(
                json, JsonOptions)!;

        Assert.Multiple(() =>
        {
            Assert.That(rejection.Ok, Is.False);
            Assert.That(
                rejection.Reason,
                Is.EqualTo("Quote not found."));
            Assert.That(
                rejection.RetryHint,
                Is.EqualTo("Use an exact quote."));
        });
    }
}