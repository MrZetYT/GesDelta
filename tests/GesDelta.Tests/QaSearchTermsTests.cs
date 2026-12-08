using GesDelta.Storage;

namespace GesDelta.Tests;

[TestFixture]
public class QaSearchTermsTests
{
    [Test]
    public void Build_PhrasesAreAlternatives()
    {
        var result = QaSearchTerms.Build(["граф знаний", "knowledge graph"]);
        Assert.That(result.TsQuery, Is.EqualTo("\"граф знаний\" or \"knowledge graph\""));
        Assert.That(result.Patterns, Is.EqualTo(new[] { "%граф знаний%", "%knowledge graph%" }));
    }

    [Test]
    public void Build_EscapesLikeWildcardsAndBackslash()
    {
        var result = QaSearchTerms.Build([@"a\b%_c"]);
        Assert.That(result.Patterns.Single(), Is.EqualTo(@"%a\\b\%\_c%"));
    }

    [Test]
    public void Build_EmbeddedQuotesCannotBreakPhrase()
    {
        var result = QaSearchTerms.Build(["a\" or \"b"]);
        Assert.That(result.TsQuery, Is.EqualTo("\"a  or  b\""));
    }

    [Test]
    public void Build_EmptyTermsAndLimits()
    {
        var empty = QaSearchTerms.Build([]);
        Assert.That(empty.TsQuery, Is.Empty);
        Assert.That(empty.Patterns, Is.Empty);
        Assert.Throws<ArgumentException>(() => QaSearchTerms.Build(["a", "b", "c", "d", "e", "f"]));
        Assert.Throws<ArgumentException>(() => QaSearchTerms.Build([new string('a', 61)]));
        Assert.Throws<ArgumentException>(() => QaSearchTerms.Build([" "]));
        Assert.Throws<ArgumentException>(() => QaSearchTerms.Build(["a\0b"]));
    }
}
