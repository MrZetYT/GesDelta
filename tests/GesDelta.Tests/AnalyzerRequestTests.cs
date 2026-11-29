using System.Text.Json;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public class AnalyzerRequestTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static AnalyzerRequest CreateRequest() =>
        new(
            ChangeId: 123,
            Topic: "Гибридные интеллектуальные системы",
            Kind: ChangeKind.New,
            Material: new AnalyzerMaterial(
                "Neurosymbolic systems",
                "https://example.com/article",
                null),
            Text: "Neural networks recognize patterns.",
            TextIsFragment: false,
            Description: AnalyzerDescription.Empty,
            ExistingClaims: [],
            Feedback: null);

    [Test]
    public void Serialize_NewChange_MatchesInputContract()
    {
        var request = CreateRequest();

        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(request, JsonOptions));

        var root = document.RootElement;
        var material = root.GetProperty("material");

        Assert.Multiple(() =>
        {
            Assert.That(
                root.EnumerateObject().Count(),
                Is.EqualTo(9));

            Assert.That(
                root.GetProperty("changeId").GetInt64(),
                Is.EqualTo(123));

            Assert.That(
                root.GetProperty("topic").GetString(),
                Is.EqualTo(request.Topic));

            Assert.That(
                root.GetProperty("kind").GetString(),
                Is.EqualTo("New"));

            Assert.That(
                root.GetProperty("text").GetString(),
                Is.EqualTo(request.Text));

            Assert.That(
                root.GetProperty("textIsFragment").GetBoolean(),
                Is.False);

            Assert.That(
                material.GetProperty("title").GetString(),
                Is.EqualTo(request.Material.Title));

            Assert.That(
                material.GetProperty("url").GetString(),
                Is.EqualTo(request.Material.Url));

            Assert.That(
                material.GetProperty("publishedAt").ValueKind,
                Is.EqualTo(JsonValueKind.Null));

            Assert.That(
                root.GetProperty("description")
                    .GetProperty("sections")
                    .GetArrayLength(),
                Is.Zero);

            Assert.That(
                root.GetProperty("existingClaims")
                    .GetArrayLength(),
                Is.Zero);

            Assert.That(
                root.GetProperty("feedback").ValueKind,
                Is.EqualTo(JsonValueKind.Null));
        });
    }

    [Test]
    public void Serialize_UpdatedChange_PreservesFragments()
    {
        var request = CreateRequest() with
        {
            Kind = ChangeKind.Updated,
            Text = "Newly added paragraph.",
            TextIsFragment = true
        };

        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(request, JsonOptions));

        var root = document.RootElement;

        Assert.Multiple(() =>
        {
            Assert.That(
                root.GetProperty("kind").GetString(),
                Is.EqualTo("Updated"));

            Assert.That(
                root.GetProperty("textIsFragment").GetBoolean(),
                Is.True);

            Assert.That(
                root.GetProperty("text").GetString(),
                Is.EqualTo("Newly added paragraph."));
        });
    }

    [Test]
    public void Serialize_WithExistingContext_PreservesReferences()
    {
        var request = CreateRequest() with
        {
            Description = new AnalyzerDescription(
            [
                new AnalyzerSection(
                    "neural-networks",
                    "Нейросети",
                    "Нейросети распознают образы. [c:42]")
            ]),
            ExistingClaims =
            [
                new AnalyzerExistingClaim(
                    42,
                    "neural-networks",
                    "Нейросети распознают образы.")
            ]
        };

        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(request, JsonOptions));

        var root = document.RootElement;

        var section = root.GetProperty("description")
            .GetProperty("sections")[0];

        var claim = root.GetProperty("existingClaims")[0];

        Assert.Multiple(() =>
        {
            Assert.That(
                section.GetProperty("sectionId").GetString(),
                Is.EqualTo("neural-networks"));

            Assert.That(
                section.GetProperty("title").GetString(),
                Is.EqualTo("Нейросети"));

            Assert.That(
                section.GetProperty("text").GetString(),
                Does.Contain("[c:42]"));

            Assert.That(
                claim.GetProperty("claimId").GetInt64(),
                Is.EqualTo(42));

            Assert.That(
                claim.GetProperty("sectionId").GetString(),
                Is.EqualTo("neural-networks"));

            Assert.That(
                claim.GetProperty("text").GetString(),
                Is.EqualTo("Нейросети распознают образы."));
        });
    }

    [Test]
    public void Serialize_WithFeedback_PreservesCriticInstructions()
    {
        var request = CreateRequest() with
        {
            Feedback = new AnalyzerFeedback(
                Attempt: 2,
                Reason: "Quote c1 not found.",
                RetryHint: "Use an exact quote.")
        };

        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(request, JsonOptions));

        var feedback = document.RootElement
            .GetProperty("feedback");

        Assert.Multiple(() =>
        {
            Assert.That(
                feedback.GetProperty("attempt").GetInt32(),
                Is.EqualTo(2));

            Assert.That(
                feedback.GetProperty("reason").GetString(),
                Is.EqualTo("Quote c1 not found."));

            Assert.That(
                feedback.GetProperty("retryHint").GetString(),
                Is.EqualTo("Use an exact quote."));
        });
    }

    [Test]
    public void Deserialize_RestoresRequest()
    {
        var original = CreateRequest();

        var json = JsonSerializer.Serialize(
            original,
            JsonOptions);

        var restored = JsonSerializer
            .Deserialize<AnalyzerRequest>(
                json,
                JsonOptions);

        Assert.That(restored, Is.Not.Null);

        Assert.Multiple(() =>
        {
            Assert.That(
                restored!.ChangeId,
                Is.EqualTo(original.ChangeId));

            Assert.That(
                restored.Kind,
                Is.EqualTo(original.Kind));

            Assert.That(
                restored.Topic,
                Is.EqualTo(original.Topic));

            Assert.That(
                restored.Material,
                Is.EqualTo(original.Material));

            Assert.That(
                restored.Text,
                Is.EqualTo(original.Text));

            Assert.That(
                restored.TextIsFragment,
                Is.EqualTo(original.TextIsFragment));

            Assert.That(
                restored.Description.Sections,
                Is.Empty);

            Assert.That(
                restored.ExistingClaims,
                Is.Empty);

            Assert.That(
                restored.Feedback,
                Is.Null);
        });
    }
}