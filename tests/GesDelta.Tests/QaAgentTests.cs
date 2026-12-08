using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace GesDelta.Tests;

[TestFixture]
public class QaAgentTests
{
    private const long Topic = 42;
    private const string Question = "Вопрос";
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly Guid Id = Guid.Parse("de353dc4-033c-46a9-863f-d6f90651ab9f");
    private static readonly DateTime Done = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);
    private IQaQuestionParser _parser = null!;
    private IQaQueries _queries = null!;
    private QaAgent _agent = null!;
    private int _parserResolutions;

    [SetUp]
    public void Setup()
    {
        _parser = Substitute.For<IQaQuestionParser>();
        _queries = Substitute.For<IQaQueries>();
        _parserResolutions = 0;
        _agent = new QaAgent(() => { _parserResolutions++; return _parser; }, _queries,
            new QaAnswerFormatter(TimeProvider.System), NullLogger<QaAgent>.Instance);
    }

    private void Parsed(QaQuestionType type, QaDateRange? period, string[] terms) =>
        _parser.ParseAsync(Question, Ct).Returns(Task.FromResult(new QaParseResult(
            QaParseStatus.Parsed, new(type, period, terms), null, 123, Id)));

    [Test]
    public async Task Ask_WhatChanged_PassesPeriodAndTermsAndReturnsDatabaseFacts()
    {
        var period = new QaDateRange(new(2026, 10, 1), new(2026, 10, 9));
        string[] terms = ["граф знаний", "knowledge graph"];
        Parsed(QaQuestionType.WhatChanged, period, terms);
        var result = new QaChangesResult(period, terms, Done, null, 1,
            [new(1, Done, ChangeKind.New, "Факт", "Article", "https://example.com/a")]);
        _queries.WhatChangedAsync(Topic, period, terms, Ct).Returns(Task.FromResult(result));
        var answer = await _agent.AskAsync(Topic, Question, Ct);
        Assert.That(answer.Status, Is.EqualTo(QaAnswerStatus.Answered));
        Assert.That(answer.Type, Is.EqualTo(QaQuestionType.WhatChanged));
        Assert.That(answer.QaId, Is.EqualTo(Id));
        Assert.That(answer.TokensUsed, Is.EqualTo(123));
        Assert.That(answer.Changes, Is.SameAs(result));
        Assert.That(answer.Text, Does.Contain("https://example.com/a"));
        Assert.That(answer.Text, Does.Contain("Факт"));
        await _parser.Received(1).ParseAsync(Question, Ct);
        await _queries.Received(1).WhatChangedAsync(Topic, period, terms, Ct);
        Assert.That(_queries.ReceivedCalls().Count(), Is.EqualTo(1));
        Assert.That(_parserResolutions, Is.EqualTo(1));
    }

    [Test]
    public async Task Ask_EmptyPeriod_UsesFixedTextWithNoSecondParse()
    {
        var period = new QaDateRange(new(2026, 10, 1), new(2026, 10, 9));
        string[] terms = [];
        Parsed(QaQuestionType.WhatChanged, period, terms);
        _queries.WhatChangedAsync(Topic, period, terms, Ct).Returns(Task.FromResult(
            new QaChangesResult(period, terms, null, null, 0, [])));
        var answer = await _agent.AskAsync(Topic, Question, Ct);
        Assert.That(answer.Status, Is.EqualTo(QaAnswerStatus.Answered));
        Assert.That(answer.Text, Is.EqualTo("За этот период изменений в данных нет."));
        await _parser.Received(1).ParseAsync(Question, Ct);
        Assert.That(_queries.ReceivedCalls().Count(), Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Ask_WhenFirst_UsesOnlyFirstQuery(bool found)
    {
        string[] terms = ["граф знаний", "knowledge graph"];
        Parsed(QaQuestionType.WhenFirst, null, terms);
        QaFirstOccurrence? result = found ? new(3, "Article", "https://example.com/a", Done, null) : null;
        _queries.WhenFirstAsync(Topic, terms, Ct).Returns(Task.FromResult(result));
        var answer = await _agent.AskAsync(Topic, Question, Ct);
        Assert.That(answer.Status, Is.EqualTo(QaAnswerStatus.Answered));
        Assert.That(answer.FirstOccurrence, Is.EqualTo(result));
        Assert.That(answer.Type, Is.EqualTo(QaQuestionType.WhenFirst));
        Assert.That(answer.Text, found ? Does.Contain("https://example.com/a") : Does.Contain("Понятие «граф знаний»"));
        await _parser.Received(1).ParseAsync(Question, Ct);
        await _queries.Received(1).WhenFirstAsync(Topic, terms, Ct);
        Assert.That(_queries.ReceivedCalls().Count(), Is.EqualTo(1));
    }

    [TestCase(QaQuestionType.Explain, QaAnswerStatus.ExplainDeferred, "пока не реализованы")]
    [TestCase(QaQuestionType.Unknown, QaAnswerStatus.Unknown, "Не понял вопрос")]
    public async Task Ask_UnsupportedType_DoesNotQueryDatabase(QaQuestionType type, QaAnswerStatus status, string phrase)
    {
        Parsed(type, null, type == QaQuestionType.Explain ? ["term"] : []);
        var answer = await _agent.AskAsync(Topic, Question, Ct);
        Assert.That(answer.Status, Is.EqualTo(status));
        Assert.That(answer.Text, Does.Contain(phrase));
        Assert.That(answer.Type, Is.EqualTo(type));
        Assert.That(_queries.ReceivedCalls(), Is.Empty);
        await _parser.Received(1).ParseAsync(Question, Ct);
    }

    [TestCase(QaParseStatus.Invalid, QaAnswerStatus.Invalid, "Не понял вопрос")]
    [TestCase(QaParseStatus.ModelUnavailable, QaAnswerStatus.ModelUnavailable, "Модель сейчас недоступна")]
    public async Task Ask_ParseFailure_DoesNotQueryDatabase(QaParseStatus parseStatus, QaAnswerStatus status, string phrase)
    {
        _parser.ParseAsync(Question, Ct).Returns(Task.FromResult(new QaParseResult(parseStatus, null, "reason", 7, Id)));
        var answer = await _agent.AskAsync(Topic, Question, Ct);
        Assert.That(answer.Status, Is.EqualTo(status));
        Assert.That(answer.Text, Does.Contain(phrase));
        Assert.That(answer.QaId, Is.EqualTo(Id));
        Assert.That(answer.TokensUsed, Is.EqualTo(7));
        Assert.That(answer.Type, Is.Null);
        Assert.That(_queries.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task Ask_NulInTerms_IsInvalidWithoutQuery()
    {
        Parsed(QaQuestionType.WhenFirst, null, ["bad\0term"]);
        Assert.That((await _agent.AskAsync(Topic, Question, Ct)).Status, Is.EqualTo(QaAnswerStatus.Invalid));
        Assert.That(_queries.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task ShortcutAndChangelog_NeverResolveParser()
    {
        _queries.WhatChangedAsync(Topic, null, Arg.Is<IReadOnlyList<string>>(x => x.Count == 0), Ct)
            .Returns(Task.FromResult(new QaChangesResult(null, [], null, null, 0, [])));
        var page = new QaChangelogPage([], Done);
        _queries.GetChangelogAsync(Topic, Done, Ct).Returns(Task.FromResult(page));
        var answer = await _agent.GetChangesSinceLastRunAsync(Topic, Ct);
        var journal = await _agent.GetChangelogAsync(Topic, Done, Ct);
        Assert.That(answer.TokensUsed, Is.Zero);
        Assert.That(answer.Status, Is.EqualTo(QaAnswerStatus.Answered));
        Assert.That(answer.QaId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(journal.Page, Is.SameAs(page));
        Assert.That(_parserResolutions, Is.Zero);
        Assert.That(_parser.ReceivedCalls(), Is.Empty);
        Assert.That(_queries.ReceivedCalls().Count(), Is.EqualTo(2));
    }

    [Test]
    public void Cancellation_BeforeAsk_PreventsResolvingParserOrQuery()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAsync<OperationCanceledException>(() => _agent.AskAsync(Topic, Question, cts.Token));
        Assert.That(_parserResolutions, Is.Zero);
        Assert.That(_queries.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public void Cancellation_AfterParse_PreventsQuery()
    {
        using var cts = new CancellationTokenSource();
        _parser.ParseAsync(Question, cts.Token).Returns(_ =>
        {
            cts.Cancel();
            return Task.FromResult(new QaParseResult(QaParseStatus.Parsed,
                new(QaQuestionType.WhatChanged, null, []), null));
        });
        Assert.ThrowsAsync<OperationCanceledException>(() => _agent.AskAsync(Topic, Question, cts.Token));
        Assert.That(_queries.ReceivedCalls(), Is.Empty);
    }
}
