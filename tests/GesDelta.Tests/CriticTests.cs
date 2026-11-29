using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;

namespace GesDelta.Tests;

[TestFixture]
public class CriticTests
{
    private const string SourceQuote =
        "Neural networks recognize patterns.";

    private const string ConfirmationQuote =
        "Training requires data.";

    private static Critic CreateCritic() =>
        new(
            new CriticOptions
            {
                QuoteMinChars = 10,
                QuoteMaxChars = 100
            },
            new DescriptionOptions
            {
                SummaryMaxChars = 400,
                ContentMaxChars = 2000
            });

    private static AnalyzerRequest CreateRequest() =>
        new(
            ChangeId: 123,
            Topic: "Искусственный интеллект",
            Kind: ChangeKind.New,
            Material: new AnalyzerMaterial(
                "Neural networks",
                "https://example.com/article",
                null),
            Text: SourceQuote + "\n\n" + ConfirmationQuote,
            TextIsFragment: false,
            Description: new AnalyzerDescription(
            [
                new AnalyzerSection(
                    "training",
                    "Обучение",
                    "Для обучения нужны данные. [c:42]")
            ]),
            ExistingClaims:
            [
                new AnalyzerExistingClaim(
                    42,
                    "training",
                    "Для обучения нужны данные.")
            ],
            Feedback: null);

    private static AnalyzerResponse CreateResponse() =>
        new(
            Ok: true,
            Relevant: true,
            Summary: "Добавлены сведения о нейросетях.",
            Claims:
            [
                new AnalyzerClaim(
                    "c1",
                    "Нейросети распознают образы.",
                    SourceQuote,
                    "Нейросети распознают образы.")
            ],
            Confirms: [],
            Operations:
            [
                new AnalyzerOperation(
                    Op: AnalyzerOperationKinds.AddSection,
                    Content: "Нейросети распознают образы. [[c1]]",
                    Title: "Нейросети")
            ]);

    private static AnalyzerAttemptResult CreateAttempt(
        AnalyzerResponse response,
        AnalyzerRequest? request = null)
    {
        var effectiveRequest = request ?? CreateRequest();

        return new AnalyzerAttemptResult(
            EffectiveRequest: effectiveRequest,
            Request: new LlmRequest(
                "system",
                "user",
                null,
                new LlmProfile(0.2, 2000, 120)),
            Completion: new LlmResult(
                true, "{}", null, 100, "fake"),
            Parsed: AnalyzerParseResult.Success(response),
            PromptVersion: 2,
            TextTruncated: false,
            DescriptionOverLimit: false);
    }

    private static CriticResult Validate(
        AnalyzerResponse response,
        AnalyzerRequest? request = null) =>
        CreateCritic().Validate(
            CreateAttempt(response, request));

    private static void AssertAccepted(CriticResult result)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True, result.Reason);
            Assert.That(result.Reason, Is.Null);
            Assert.That(result.RetryHint, Is.Null);
        });
    }

    private static void AssertRejected(
        CriticResult result,
        int check)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason,
                Does.Contain($"[{check}]"));

            Assert.That(result.RetryHint,
                Is.Not.Null.And.Not.Empty);
        });
    }

    // Позитивные сценарии.

    [Test]
    public void Validate_ValidResponse_IsAccepted()
    {
        AssertAccepted(Validate(CreateResponse()));
    }

    [Test]
    public void Validate_IrrelevantResponse_IsAccepted()
    {
        var response = CreateResponse() with
        {
            Relevant = false,
            Claims = [],
            Confirms = [],
            Operations = []
        };

        AssertAccepted(Validate(response));
    }

    [Test]
    public void Validate_ConfirmsOnly_IsAccepted()
    {
        var response = CreateResponse() with
        {
            Claims = [],
            Operations = [],
            Confirms =
            [
                new AnalyzerConfirm(
                    42,
                    ConfirmationQuote,
                    "Для обучения нужны данные.")
            ]
        };

        AssertAccepted(Validate(response));
    }

    [Test]
    public void Validate_AppendToExistingSection_IsAccepted()
    {
        var response = CreateResponse() with
        {
            Operations =
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AppendToSection,
                    "Новый факт. [[c1]]",
                    SectionId: "training")
            ]
        };

        AssertAccepted(Validate(response));
    }

    // Проверка №1.

    [Test]
    public void Validate_InvalidJson_IsRejected()
    {
        var attempt = CreateAttempt(CreateResponse()) with
        {
            Parsed = AnalyzerResponseParser.Parse("{broken")
        };

        AssertRejected(CreateCritic().Validate(attempt), 1);
    }

    [Test]
    public void Validate_MissingOperations_IsRejected()
    {
        const string json = """
            {
              "ok": true,
              "relevant": true,
              "summary": "Новые сведения.",
              "claims": [],
              "confirms": []
            }
            """;

        var attempt = CreateAttempt(CreateResponse()) with
        {
            Parsed = AnalyzerResponseParser.Parse(json)
        };

        AssertRejected(CreateCritic().Validate(attempt), 1);
    }

    [TestCase("length")]
    [TestCase("empty")]
    public void Validate_InvalidCompletion_IsRejected(
        string reason)
    {
        var attempt = CreateAttempt(CreateResponse()) with
        {
            Completion = new LlmResult(
                false, null, reason, 100, "fake"),
            Parsed = null
        };

        AssertRejected(CreateCritic().Validate(attempt), 1);
    }

    [Test]
    public void Validate_TransportFailure_IsNotCriticRejection()
    {
        var attempt = CreateAttempt(CreateResponse()) with
        {
            Completion = new LlmResult(
                false, null, "network", 0, "fake"),
            Parsed = null
        };

        Assert.Throws<InvalidOperationException>(
            () => CreateCritic().Validate(attempt));
    }

    [Test]
    public void Validate_UnknownOperation_IsRejected()
    {
        var response = CreateResponse() with
        {
            Operations =
            [
                new AnalyzerOperation(
                    "delete_section",
                    "Текст. [[c1]]")
            ]
        };

        AssertRejected(Validate(response), 1);
    }

    // Проверка №2.

    [TestCase("")]
    [TestCase("   ")]
    public void Validate_EmptySummary_IsRejected(string summary)
    {
        var response = CreateResponse() with
        {
            Summary = summary
        };

        AssertRejected(Validate(response), 2);
    }

    [Test]
    public void Validate_LongSummary_IsRejected()
    {
        var response = CreateResponse() with
        {
            Summary = new string('a', 401)
        };

        AssertRejected(Validate(response), 2);
    }

    [Test]
    public void Validate_SummaryAtLimit_IsAccepted()
    {
        var response = CreateResponse() with
        {
            Summary = new string('a', 400)
        };

        AssertAccepted(Validate(response));
    }

    // Проверка №3.

    [Test]
    public void Validate_IrrelevantWithChanges_IsRejected()
    {
        var response = CreateResponse() with
        {
            Relevant = false
        };

        AssertRejected(Validate(response), 3);
    }

    // Проверка №4.

    [TestCase("Neural networks classify patterns.")]
    [TestCase("neural networks recognize patterns.")]
    [TestCase("Neural networks recognize patterns!")]
    public void Validate_ModifiedQuote_IsRejected(string quote)
    {
        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0] with { Quote = quote }
            ]
        };

        AssertRejected(Validate(response), 4);
    }

    [Test]
    public void Validate_WhitespaceInQuote_IsNormalized()
    {
        var request = CreateRequest() with
        {
            Text = "Neural  networks\n\t recognize patterns."
        };

        AssertAccepted(Validate(CreateResponse(), request));
    }

    [Test]
    public void Validate_QuoteOutsideEffectiveText_IsRejected()
    {
        var request = CreateRequest() with
        {
            Text = "Neural networks"
        };

        var attempt = CreateAttempt(
            CreateResponse(), request) with
        {
            TextTruncated = true
        };

        AssertRejected(CreateCritic().Validate(attempt), 4);
    }

    // Проверка №5.

    [TestCase(9, false)]
    [TestCase(10, true)]
    [TestCase(100, true)]
    [TestCase(101, false)]
    public void Validate_QuoteLength_RespectsLimits(
        int length,
        bool accepted)
    {
        var quote = new string('a', length);

        var request = CreateRequest() with
        {
            Text = quote
        };

        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0] with { Quote = quote }
            ]
        };

        var result = Validate(response, request);

        if (accepted)
            AssertAccepted(result);
        else
            AssertRejected(result, 5);
    }

    // Проверка №6.

    [Test]
    public void Validate_DuplicateRef_IsRejected()
    {
        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0],
                response.Claims[0]
            ]
        };

        AssertRejected(Validate(response), 6);
    }

    [TestCase("c0")]
    [TestCase("c01")]
    [TestCase("C1")]
    [TestCase("unknown")]
    public void Validate_InvalidLocalRef_IsRejected(string reference)
    {
        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0] with { Ref = reference }
            ]
        };

        AssertRejected(Validate(response), 6);
    }

    [Test]
    public void Validate_UndeclaredMarker_IsRejected()
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Content = "Текст. [[c1]][[c9]]"
                }
            ]
        };

        AssertRejected(Validate(response), 6);
    }

    [Test]
    public void Validate_UnusedClaim_IsRejected()
    {
        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0],
                response.Claims[0] with { Ref = "c2" }
            ]
        };

        AssertRejected(Validate(response), 6);
    }

    [Test]
    public void Validate_RepeatedMarker_IsAccepted()
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Content = "Факт. [[c1]]\n\nФакт. [[c1]]"
                }
            ]
        };

        AssertAccepted(Validate(response));
    }

    // Проверка №7.

    [Test]
    public void Validate_UnknownSection_IsRejected()
    {
        var response = CreateResponse() with
        {
            Operations =
            [
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AppendToSection,
                    "Новый факт. [[c1]]",
                    SectionId: "unknown")
            ]
        };

        AssertRejected(Validate(response), 7);
    }

    [Test]
    public void Validate_AppendToNewSection_IsRejected()
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0],
                new AnalyzerOperation(
                    AnalyzerOperationKinds.AppendToSection,
                    "Новый факт. [[c1]]",
                    SectionId: "нейросети")
            ]
        };

        AssertRejected(Validate(response), 7);
    }

    // Проверка №8.

    [Test]
    public void Validate_UnknownConfirmedClaim_IsRejected()
    {
        var response = CreateResponse() with
        {
            Confirms =
            [
                new AnalyzerConfirm(
                    999,
                    ConfirmationQuote,
                    "Для обучения нужны данные.")
            ]
        };

        AssertRejected(Validate(response), 8);
    }

    [Test]
    public void Validate_UnknownConfirmationQuote_IsRejected()
    {
        var response = CreateResponse() with
        {
            Confirms =
            [
                new AnalyzerConfirm(
                    42,
                    "Training requires magic.",
                    "Для обучения нужна магия.")
            ]
        };

        AssertRejected(Validate(response), 8);
    }

    // Проверка №9.

    [Test]
    public void Validate_RelevantWithoutChanges_IsRejected()
    {
        var response = CreateResponse() with
        {
            Claims = [],
            Confirms = [],
            Operations = []
        };

        AssertRejected(Validate(response), 9);
    }

    // Проверка №10.

    [TestCase("")]
    [TestCase("   ")]
    public void Validate_MissingClaimTranslation_IsRejected(
        string translation)
    {
        var response = CreateResponse();

        response = response with
        {
            Claims =
            [
                response.Claims[0] with
                {
                    QuoteRu = translation
                }
            ]
        };

        AssertRejected(Validate(response), 10);
    }

    [Test]
    public void Validate_MissingConfirmTranslation_IsRejected()
    {
        var response = CreateResponse() with
        {
            Confirms =
            [
                new AnalyzerConfirm(
                    42, ConfirmationQuote, "")
            ]
        };

        AssertRejected(Validate(response), 10);
    }

    // Проверки №11 и №12.

    [TestCase("")]
    [TestCase("Факт без маркера.")]
    [TestCase("Факт. [[c1]]\n\nАбзац без маркера.")]
    [TestCase("Факт. [[c1]]\r\n \r\nАбзац без маркера.")]
    public void Validate_ParagraphWithoutMarker_IsRejected(
        string content)
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Content = content
                }
            ]
        };

        AssertRejected(Validate(response), 11);
    }

    [TestCase("Факт. [[c1]] [c:42]")]
    [TestCase("# Заголовок\nФакт. [[c1]]")]
    [TestCase("## Заголовок\nФакт. [[c1]]")]
    [TestCase("Факт. [[c1]]\n   ### Заголовок")]
    public void Validate_ForbiddenContent_IsRejected(
        string content)
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Content = content
                }
            ]
        };

        AssertRejected(Validate(response), 12);
    }

    [TestCase(2000, true)]
    [TestCase(2001, false)]
    public void Validate_ContentLength_RespectsLimit(
        int length,
        bool accepted)
    {
        const string marker = " [[c1]]";

        var content = new string(
            'a', length - marker.Length) + marker;

        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Content = content
                }
            ]
        };

        var result = Validate(response);

        if (accepted)
            AssertAccepted(result);
        else
            AssertRejected(result, 12);
    }

    // Проверка №13.

    [TestCase("")]
    [TestCase("!!!")]
    [TestCase("# Нейросети")]
    [TestCase("Нейросети\nОбучение")]
    public void Validate_InvalidSectionTitle_IsRejected(
        string title)
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Title = title
                }
            ]
        };

        AssertRejected(Validate(response), 13);
    }

    [Test]
    public void Validate_DuplicateExistingSlug_IsRejected()
    {
        var request = CreateRequest() with
        {
            Description = new AnalyzerDescription(
            [
                new AnalyzerSection(
                    "нейросети",
                    "Нейросети",
                    "Существующий текст.")
            ])
        };

        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0] with
                {
                    Title = "НЕЙРОСЕТИ!"
                }
            ]
        };

        AssertRejected(Validate(response, request), 13);
    }

    [Test]
    public void Validate_DuplicateNewSlug_IsRejected()
    {
        var response = CreateResponse();

        response = response with
        {
            Operations =
            [
                response.Operations[0],
                response.Operations[0] with
                {
                    Title = "Нейросети!"
                }
            ]
        };

        AssertRejected(Validate(response), 13);
    }

    // Накопление нарушений.

    [Test]
    public void Validate_MultipleViolations_ReportsAll()
    {
        var response = CreateResponse();

        response = response with
        {
            Summary = "",
            Claims =
            [
                response.Claims[0] with
                {
                    Quote = "Fake quote.",
                    QuoteRu = ""
                }
            ],
            Operations =
            [
                response.Operations[0] with
                {
                    Content = "Текст без маркера."
                }
            ]
        };

        var result = Validate(response);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Does.Contain("[2]"));
            Assert.That(result.Reason, Does.Contain("[4]"));
            Assert.That(result.Reason, Does.Contain("[6]"));
            Assert.That(result.Reason, Does.Contain("[10]"));
            Assert.That(result.Reason, Does.Contain("[11]"));
        });
    }
}