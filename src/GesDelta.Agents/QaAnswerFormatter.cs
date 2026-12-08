using System.Globalization;
using System.Resources;
using System.Text;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Agents;

// Pure formatting: no database access, no LLM, no clock reads except time zone.
public sealed class QaAnswerFormatter(TimeProvider time)
{
    private static readonly ResourceManager Texts = new(
        "GesDelta.Agents.Resources.QaTexts", typeof(QaAnswerFormatter).Assembly);

    private static string Text(string key, params object[] args)
    {
        var template = Texts.GetString(key, CultureInfo.InvariantCulture)
            ?? throw new InvalidOperationException($"Missing QA resource: {key}");
        return string.Format(CultureInfo.InvariantCulture, template, args);
    }

    private string LocalDate(DateTime utc, string format = "dd.MM.yyyy") =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, time.LocalTimeZone)
            .ToString(format, CultureInfo.InvariantCulture);

    private static string CalendarDate(DateOnly date) =>
        date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static string Kind(ChangeKind kind) => kind switch
    {
        ChangeKind.New => Text("New"),
        ChangeKind.Updated => Text("Updated"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Summary(QaChangeItem item) => string.IsNullOrWhiteSpace(item.Summary)
        ? Text("MissingSummary") : item.Summary;

    public string WhatChanged(QaChangesResult result)
    {
        var answer = new StringBuilder();
        if (result.Total == 0)
        {
            answer.Append(result.Period is not null ? Text("EmptyPeriod")
                : result.LastDoneAtUtc is null ? Text("NeverUpdated")
                : result.Terms.Count == 0 ? Text("EmptySince")
                : Text("EmptySinceTerm", result.Terms[0]));
        }
        else
        {
            var periodText = result.Period is { } range
                ? Text("Period", CalendarDate(range.From), CalendarDate(range.To))
                : Text("SinceLastUpdate", LocalDate(result.LastDoneAtUtc!.Value));
            answer.Append(Text("ChangesHeader", result.Total, periodText));
            if (result.Terms.Count > 0)
                answer.Append(Text("ByTerms", string.Join(", ", result.Terms)));
            answer.AppendLine();
            for (int i = 0; i < result.Items.Count; i++)
            {
                var item = result.Items[i];
                answer.AppendLine().AppendLine(Text("ChangeItem", i + 1,
                    LocalDate(item.DoneAtUtc), Kind(item.Kind), Summary(item)));
                answer.AppendLine(Text("SourceLine", item.Title, item.Url));
            }
            if (result.Total > result.Items.Count)
                answer.AppendLine().Append(Text("More", result.Total - result.Items.Count));
        }
        if (result.LastDoneAtUtc is { } last &&
            result.LastRun is { Status: RunStatus.NoChanges, FinishedAtUtc: { } finished } && finished > last)
            answer.AppendLine().Append(Text("LastCheck", LocalDate(finished)));
        return answer.ToString().TrimEnd();
    }

    public string WhenFirst(QaFirstOccurrence? result, string term)
    {
        if (result is null) return Text("FirstNotFound", term);
        return string.Join(Environment.NewLine,
            Text("First", LocalDate(result.FetchedAtUtc), result.Title),
            Text("Published", result.PublishedAtUtc is { } published
                ? LocalDate(published) : Text("UnknownDate"), result.Url),
            Text("FirstDisclaimer"));
    }

    public string Changelog(QaChangelogPage page)
    {
        if (page.Groups.Count == 0) return Text("ChangelogEmpty");
        return string.Join(Environment.NewLine + Environment.NewLine, page.Groups.Select(g =>
            string.Join(Environment.NewLine, new[] { Text("ChangelogHeader", LocalDate(g.DoneAtUtc, "dd.MM.yyyy HH:mm")) }
                .Concat(g.Items.Select(i => Text("ChangelogItem", Kind(i.Kind), Summary(i), i.Title, i.Url))))));
    }

    public string Unknown() => Text("Unknown");
    public string ExplainDeferred() => Text("ExplainDeferred");
    public string ModelUnavailable() => Text("ModelUnavailable");
}
