using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Core.Options;

namespace GesDelta.Tests;

[TestFixture]
public class CriticQuoteRegressionTests
{
    private const string SourceText =
        "We test FLARE on tabular data, using 42 datasets " +
        "of OpenML-CC18 and the 38 classification tasks " +
        "of TabArena. On CC18, FLARE exceeds the compared " +
        "rule learners by 7.69 to 12.38 macro-F1 points.";

    private const string ClaimText =
        "FLARE превосходит сравниваемые алгоритмы " +
        "обучения правилам на 7,69–12,38 балла macro-F1.";

    [TestCase("...")]
    [TestCase("…")]
    public void Validate_OmittedWordsInQuote_IsRejected(
        string ellipsis)
    {
        var quote =
            "We test FLARE on tabular data, using 42 datasets " +
            $"of OpenML-CC18 {ellipsis} On CC18, FLARE exceeds " +
            "the compared rule learners by 7.69 to 12.38 " +
            "macro-F1 points.";

        var result = CreateCritic().Validate(
            CreateAttempt(quote));

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);

            Assert.That(
                result.Reason,
                Does.Contain("[4]"));

            Assert.That(
                result.Reason,
                Does.Contain("c1"));
        });
    }

    [Test]
    public void Validate_ContiguousQuote_IsAccepted()
    {
        var result = CreateCritic().Validate(
            CreateAttempt(SourceText));

        Assert.That(
            result.Ok,
            Is.True,
            result.Reason);
    }

    private static Critic CreateCritic() =>
        new(
            new CriticOptions(),
            new DescriptionOptions());

    private static AnalyzerAttemptResult CreateAttempt(
        string quote)
    {
        var request = new AnalyzerRequest(
            ChangeId: 8,
            Topic: "гибридные интеллектуальные системы",
            Kind: ChangeKind.New,
            Material: new AnalyzerMaterial(
                "FLARE",
                "https://example.com/flare",
                null),
            Text: SourceText,
            TextIsFragment: false,
            Description: AnalyzerDescription.Empty,
            ExistingClaims: [],
            Feedback: null);

        var response = new AnalyzerResponse(
            Ok: true,
            Relevant: true,
            Summary: "Добавлены результаты FLARE.",
            Claims:
            [
                new AnalyzerClaim(
                    "c1",
                    ClaimText,
                    quote,
                    "FLARE превосходит сравниваемые алгоритмы.")
            ],
            Confirms: [],
            Operations:
            [
                new AnalyzerOperation(
                    Op: AnalyzerOperationKinds.AddSection,
                    Content: ClaimText + " [[c1]]",
                    Title: "FLARE",
                    SectionId: null)
            ]);

        return new AnalyzerAttemptResult(
            EffectiveRequest: request,
            Request: new LlmRequest(
                "System",
                "User",
                null,
                new LlmProfile(0.2, 4096, 120)),
            Completion: new LlmResult(
                true, "{}", null, 100, "fake-model"),
            Parsed: AnalyzerParseResult.Success(response),
            PromptVersion: 3,
            TextTruncated: false,
            DescriptionOverLimit: false);
    }
}