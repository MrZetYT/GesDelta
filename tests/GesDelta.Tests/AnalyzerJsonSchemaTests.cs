using System.Text.Json;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class AnalyzerJsonSchemaTests
{
    [Test]
    public void Value_IsValidJsonObject()
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        Assert.That(
            document.RootElement.ValueKind,
            Is.EqualTo(JsonValueKind.Object));
    }

    [Test]
    public void Schema_ContainsAllResponseProperties()
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        var root = document.RootElement;
        var properties = root.GetProperty("properties");

        Assert.Multiple(() =>
        {
            Assert.That(
                root.GetProperty("type").GetString(),
                Is.EqualTo("object"));

            Assert.That(
                properties.EnumerateObject()
                    .Select(p => p.Name),
                Is.EquivalentTo(new[]
                {
                    "ok",
                    "relevant",
                    "summary",
                    "claims",
                    "confirms",
                    "operations"
                }));
        });
    }

    [TestCase("claims", "ref", "text", "quote", "quoteRu")]
    [TestCase("confirms", "claimId", "quote", "quoteRu")]
    [TestCase("operations", "op", "content", "title", "sectionId")]
    public void Schema_ContainsNestedProperties(
        string collection,
        params string[] expectedProperties)
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        var array = document.RootElement
            .GetProperty("properties")
            .GetProperty(collection);

        var items = array.GetProperty("items");

        Assert.Multiple(() =>
        {
            Assert.That(
                array.GetProperty("type").GetString(),
                Is.EqualTo("array"));

            Assert.That(
                items.GetProperty("type").GetString(),
                Is.EqualTo("object"));

            Assert.That(
                items.GetProperty("properties")
                    .EnumerateObject()
                    .Select(p => p.Name),
                Is.EquivalentTo(expectedProperties));
        });
    }

    [Test]
    public void Schema_AllObjectsAreStrict()
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        var root = document.RootElement;

        AssertStrictObject(root);

        var properties = root.GetProperty("properties");

        foreach (var name in new[]
                 {
                     "claims",
                     "confirms",
                     "operations"
                 })
        {
            AssertStrictObject(
                properties.GetProperty(name)
                    .GetProperty("items"));
        }
    }

    [TestCase("title")]
    [TestCase("sectionId")]
    public void Schema_OperationOptionalValuesAreNullable(
        string propertyName)
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        var property = document.RootElement
            .GetProperty("properties")
            .GetProperty("operations")
            .GetProperty("items")
            .GetProperty("properties")
            .GetProperty(propertyName);

        Assert.That(
            property.GetProperty("type")
                .EnumerateArray()
                .Select(x => x.GetString()),
            Is.EquivalentTo(new[] { "string", "null" }));
    }

    [Test]
    public void Schema_ClaimIdIsInteger()
    {
        using var document = JsonDocument.Parse(
            AnalyzerJsonSchema.Value);

        var claimId = document.RootElement
            .GetProperty("properties")
            .GetProperty("confirms")
            .GetProperty("items")
            .GetProperty("properties")
            .GetProperty("claimId");

        Assert.That(
            claimId.GetProperty("type").GetString(),
            Is.EqualTo("integer"));
    }

    private static void AssertStrictObject(JsonElement schema)
    {
        var properties = schema.GetProperty("properties")
            .EnumerateObject()
            .Select(p => p.Name)
            .ToArray();

        var required = schema.GetProperty("required")
            .EnumerateArray()
            .Select(x => x.GetString())
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(
                required,
                Is.EquivalentTo(properties));

            Assert.That(
                schema.GetProperty("additionalProperties")
                    .GetBoolean(),
                Is.False);
        });
    }
}