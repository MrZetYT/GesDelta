using System.Text.Json;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class QaOutputContractTests
{
    private static readonly DateOnly Today = new(2026, 10, 9);
    private readonly QaOutputContract _contract = new();

    [TestCase("WhatChanged", QaQuestionType.WhatChanged)]
    [TestCase("WhenFirst", QaQuestionType.WhenFirst)]
    [TestCase("Explain", QaQuestionType.Explain)]
    [TestCase("Unknown", QaQuestionType.Unknown)]
    public void Parse_RecognizesFourTypes(string type, QaQuestionType expected)
    {
        var result = _contract.Parse($$$"""{"type":"{{{type}}}","params":{"period":null,"terms":["граф знаний","knowledge graph"]}}""", Today, 5);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Parsed));
        Assert.That(result.Question!.Type, Is.EqualTo(expected));
    }

    [TestCase("null")]
    [TestCase("\"sinceLastRun\"")]
    public void Parse_LatestAliasesBecomeNullRange(string period)
    {
        var result = _contract.Parse($$$"""{"type":"WhatChanged","params":{"period":{{{period}}},"terms":[]}}""", Today, 5);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Parsed));
        Assert.That(result.Question!.Period, Is.Null);
    }

    [Test]
    public void Parse_CleansAndParsesInclusiveDates()
    {
        var result = _contract.Parse("<think>hidden</think>\n```json\n" +
            """{"type":"WhatChanged","params":{"period":{"from":"2026-09-09","to":"2026-10-09"},"terms":[" AI ","ai"]}}""" + "\n```", Today, 5);
        Assert.That(result.Question!.Period, Is.EqualTo(new QaDateRange(new(2026, 9, 9), Today)));
        Assert.That(result.Question.Terms, Is.EqualTo(new[] { "AI" }));
    }

    [TestCase("WhenFirst")]
    [TestCase("Explain")]
    public void Parse_MissingConceptBecomesUnknown(string type)
    {
        var result = _contract.Parse($$$"""{"type":"{{{type}}}","params":{"period":null,"terms":[]}}""", Today, 5);
        Assert.That(result.Question!.Type, Is.EqualTo(QaQuestionType.Unknown));
    }

    [TestCase("{}")]
    [TestCase("not json")]
    [TestCase("""{"type":"Other","params":{"period":null,"terms":[]}}""")]
    [TestCase("""{"type":"0","params":{"period":null,"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":null}""")]
    [TestCase("""{"type":"WhatChanged","params":{"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":null,"terms":null}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":null,"terms":[null]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":null,"terms":[" "]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":null,"terms":["a","b","c","d","e","f"]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":"yesterday","terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":{"from":"2026-10-10","to":"2026-10-09"},"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":{"from":"2026-10-01","to":"2026-10-10"},"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":{"from":"2026-02-30","to":"2026-10-09"},"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":{"from":"2026-10-01","to":"2026-10-09","x":1},"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","type":"Unknown","params":{"period":null,"terms":[]}}""")]
    [TestCase("""{"type":"WhatChanged","params":{"period":null,"terms":[]},"sql":"SELECT 1"}""")]
    public void Parse_RejectsInvalidContract(string json)
    {
        var result = _contract.Parse(json, Today, 5);
        Assert.That(result.Status, Is.EqualTo(QaParseStatus.Invalid));
        Assert.That(result.Question, Is.Null);
        Assert.That(result.Reason, Is.Not.Empty);
    }

    [Test]
    public void Parse_RejectsLongTermAndConfiguredLimit()
    {
        var json = JsonSerializer.Serialize(new { type = "WhenFirst", @params = new { period = (string?)null, terms = new[] { new string('a', 61) } } });
        Assert.That(_contract.Parse(json, Today, 5).Status, Is.EqualTo(QaParseStatus.Invalid));
        Assert.That(_contract.Parse("""{"type":"WhatChanged","params":{"period":null,"terms":["a","b"]}}""", Today, 1).Status, Is.EqualTo(QaParseStatus.Invalid));
    }

    [Test]
    public void Schema_ContainsAllTypesAndPeriodUnion()
    {
        using var schema = JsonDocument.Parse(_contract.JsonSchema);
        var props = schema.RootElement.GetProperty("properties");
        Assert.That(props.GetProperty("type").GetProperty("enum").EnumerateArray().Select(x => x.GetString()),
            Is.EquivalentTo(Enum.GetNames<QaQuestionType>()));
        Assert.That(props.GetProperty("params").GetProperty("properties").GetProperty("period").GetProperty("anyOf").GetArrayLength(), Is.EqualTo(3));
    }
}
