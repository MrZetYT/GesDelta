using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public class QaAnswerFormatterTests
{
    private sealed class TestTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone(
            "test+2", TimeSpan.FromHours(2), "test+2", "test+2");
    }

    private static readonly DateTime Done = new(2026, 10, 8, 22, 30, 0, DateTimeKind.Utc);
    private static QaAnswerFormatter Formatter() => new(new TestTime());
    private static QaChangeItem Item() => new(1, Done, ChangeKind.New, "Новый факт", "Article", "https://example.com/a");

    [Test]
    public void WhatChanged_DisplaysLocalDateLinksAndOmittedCount()
    {
        var run = new QaLastRun(RunStatus.NoChanges, Done.AddDays(1), Done.AddDays(1));
        var answer = Formatter().WhatChanged(new(null, ["граф знаний"], Done, run, 12, [Item()]));
        Assert.That(answer, Does.Contain("Изменений: 12. С последнего обновления описания (09.10.2026), по запросу: граф знаний"));
        Assert.That(answer, Does.Contain("1. 09.10.2026 · Новое · Новый факт"));
        Assert.That(answer, Does.Contain("Article — https://example.com/a"));
        Assert.That(answer, Does.Contain("и ещё 11"));
        Assert.That(answer, Does.Contain("Последняя проверка 10.10.2026: изменений нет."));
    }

    [Test]
    public void WhatChanged_EmptyResultsAreDistinct()
    {
        Assert.That(Formatter().WhatChanged(new(new(new(2026, 10, 1), new(2026, 10, 9)), [], null, null, 0, [])),
            Is.EqualTo("За этот период изменений в данных нет."));
        Assert.That(Formatter().WhatChanged(new(null, ["quantum"], Done, null, 0, [])),
            Is.EqualTo("С последнего обновления описания по «quantum» изменений нет."));
        Assert.That(Formatter().WhatChanged(new(null, [], null, null, 0, [])),
            Is.EqualTo("Описание ещё не обновлялось, изменений в данных нет."));
        Assert.That(Formatter().WhatChanged(new(null, [], Done, null, 0, [])),
            Is.EqualTo("С последнего обновления описания изменений нет."));
    }

    [TestCase(RunStatus.Failed, 1)]
    [TestCase(RunStatus.Succeeded, 1)]
    [TestCase(RunStatus.NoChanges, 0)]
    public void WhatChanged_LastCheckOnlyForLaterNoChanges(RunStatus status, int days)
    {
        var run = new QaLastRun(status, Done.AddDays(days), Done.AddDays(days));
        Assert.That(Formatter().WhatChanged(new(null, [], Done, run, 1, [Item()])),
            Does.Not.Contain("Последняя проверка"));
    }

    [Test]
    public void WhenFirst_SeparatesPublicationAndFetchDates()
    {
        var hit = new QaFirstOccurrence(1, "Article", "https://example.com/a", Done, Done.AddDays(-2));
        var answer = Formatter().WhenFirst(hit, "term");
        Assert.That(answer, Does.Contain("В наших данных впервые встретилось 09.10.2026: Article."));
        Assert.That(answer, Does.Contain("Опубликовано: 07.10.2026. https://example.com/a"));
        Assert.That(answer, Does.Contain("не обязательно первое появление в мире"));
        Assert.That(Formatter().WhenFirst(hit with { PublishedAtUtc = null }, "term"), Does.Contain("дата неизвестна"));
        Assert.That(Formatter().WhenFirst(null, "term"), Is.EqualTo("Понятие «term» в наших данных не встречается."));
    }

    [Test]
    public void Changelog_UsesLocalGroupHeaderAndResourcePhrases()
    {
        var answer = Formatter().Changelog(new([new(Done, [Item()])], null));
        Assert.That(answer, Does.Contain("Обновление 09.10.2026 00:30"));
        Assert.That(answer, Does.Contain("Новое · Новый факт · Article, https://example.com/a"));
        Assert.That(Formatter().ExplainDeferred(), Does.Contain("пока не реализованы"));
        Assert.That(Formatter().Unknown(), Does.Contain("двух видов"));
        Assert.That(Formatter().ModelUnavailable(), Does.Contain("Модель сейчас недоступна"));
    }
}
