using GesDelta.Cli;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using NSubstitute;

namespace GesDelta.Tests;

[TestFixture]
public class QaCliCommandTests
{
    private static readonly DateTime Cursor = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Test]
    public void Parse_ValidForms_PreservesQuestionAndCursor()
    {
        Assert.That(QaCliCommand.TryParse(["ask", "10", "Что нового = за неделю?"], out var ask), Is.True);
        Assert.That(ask, Is.EqualTo(new QaCliCommand(10, "Что нового = за неделю?", false, null)));
        Assert.That(QaCliCommand.TryParse(["changes", "10"], out var log), Is.True);
        Assert.That(log, Is.EqualTo(new QaCliCommand(10, null, false, null)));
        Assert.That(QaCliCommand.TryParse(["changes", "10", "--last"], out var last), Is.True);
        Assert.That(last, Is.EqualTo(new QaCliCommand(10, null, true, null)));
        Assert.That(QaCliCommand.TryParse(["changes", "10", "--before", Cursor.ToString("O")], out var before), Is.True);
        Assert.That(before, Is.EqualTo(new QaCliCommand(10, null, false, Cursor)));
        Assert.That(before!.BeforeUtc!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public void Parse_InvalidForms_ReturnFalse()
    {
        string[][] invalid = [[], ["ask"], ["ask", "0", "q"], ["ask", "10", " "],
            ["ask", "10", "two", "words"], ["changes", "-1"], ["changes", "10", "--other"],
            ["changes", "10", "--last", "extra"], ["changes", "10", "--before"],
            ["changes", "10", "--before", "2026-10-09T12:00:00.0000000"],
            ["changes", "10", "--before", "2026-10-09T12:00:00.0000000+03:00"],
            ["status", "10"]];
        foreach (var args in invalid)
            Assert.That(QaCliCommand.TryParse(args, out _), Is.False, string.Join(" ", args));
    }

    [TestCase(QaAnswerStatus.Answered, 0)]
    [TestCase(QaAnswerStatus.Unknown, 0)]
    [TestCase(QaAnswerStatus.ExplainDeferred, 0)]
    [TestCase(QaAnswerStatus.Invalid, 1)]
    [TestCase(QaAnswerStatus.ModelUnavailable, 1)]
    public async Task Execute_Ask_OutputsTextAndStatusCode(QaAnswerStatus status, int expectedCode)
    {
        var service = Substitute.For<IMonitoringService>();
        service.AskAsync(10, "q", Ct).Returns(Task.FromResult(new QaAnswer(status, "ответ", null, Guid.NewGuid(), 1)));
        using var output = new StringWriter();
        var code = await new QaCliCommand(10, "q", false, null).ExecuteAsync(service, output, Ct);
        Assert.That(code, Is.EqualTo(expectedCode));
        Assert.That(output.ToString(), Does.Contain("ответ"));
        await service.Received(1).AskAsync(10, "q", Ct);
        Assert.That(service.ReceivedCalls().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Execute_Last_UsesShortcut()
    {
        var service = Substitute.For<IMonitoringService>();
        service.GetChangesSinceLastRunAsync(10, Ct).Returns(Task.FromResult(
            new QaAnswer(QaAnswerStatus.Answered, "изменения", QaQuestionType.WhatChanged, Guid.NewGuid(), 0)));
        using var output = new StringWriter();
        Assert.That(await new QaCliCommand(10, null, true, null).ExecuteAsync(service, output, Ct), Is.Zero);
        Assert.That(output.ToString(), Does.Contain("изменения"));
        await service.Received(1).GetChangesSinceLastRunAsync(10, Ct);
        Assert.That(service.ReceivedCalls().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task Execute_Changelog_PrintsReusableCursor()
    {
        var service = Substitute.For<IMonitoringService>();
        service.GetChangelogAsync(10, null, Ct).Returns(Task.FromResult(new QaChangelogAnswer("журнал", new([], Cursor))));
        using var output = new StringWriter();
        Assert.That(await new QaCliCommand(10, null, false, null).ExecuteAsync(service, output, Ct), Is.Zero);
        Assert.That(output.ToString(), Does.Contain("журнал"));
        Assert.That(output.ToString(), Does.Contain("changes 10 --before " + Cursor.ToString("O")));
        await service.Received(1).GetChangelogAsync(10, null, Ct);
        Assert.That(service.ReceivedCalls().Count(), Is.EqualTo(1));
    }
}
