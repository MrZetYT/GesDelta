using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.Extensions.Logging;

namespace GesDelta.Agents;

// Scoped; the parser is resolved only for natural-language questions.
public sealed class QaAgent(Func<IQaQuestionParser> parser, IQaQueries queries,
    QaAnswerFormatter formatter, ILogger<QaAgent> logger)
{
    public async Task<QaAnswer> AskAsync(long topicId, string question, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ct.ThrowIfCancellationRequested();
        var parsed = await parser().ParseAsync(question, ct);
        ct.ThrowIfCancellationRequested();
        var id = parsed.QaId ?? Guid.NewGuid();
        var tokens = parsed.TokensUsed;
        var q = parsed.Question;
        QaAnswer answer;
        if (parsed.Status == QaParseStatus.ModelUnavailable)
            answer = new(QaAnswerStatus.ModelUnavailable, formatter.ModelUnavailable(), null, id, tokens);
        else if (parsed.Status != QaParseStatus.Parsed || q is null ||
                 q.Terms.Any(t => t.Contains('\0')))
            answer = new(QaAnswerStatus.Invalid, formatter.Unknown(), null, id, tokens);
        else
            answer = q.Type switch
            {
                QaQuestionType.WhatChanged => await ChangesAsync(topicId, q.Period, q.Terms, id, tokens, ct),
                QaQuestionType.WhenFirst when q.Terms.Count > 0 => await FirstAsync(topicId, q.Terms, id, tokens, ct),
                QaQuestionType.Explain when q.Terms.Count > 0 => new(QaAnswerStatus.ExplainDeferred,
                    formatter.ExplainDeferred(), q.Type, id, tokens),
                _ => new(QaAnswerStatus.Unknown, formatter.Unknown(), QaQuestionType.Unknown, id, tokens)
            };
        ct.ThrowIfCancellationRequested();
        Log(topicId, answer, q?.Period, q?.Terms.Count ?? 0);
        return answer;
    }

    public async Task<QaAnswer> GetChangesSinceLastRunAsync(long topicId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ct.ThrowIfCancellationRequested();
        var answer = await ChangesAsync(topicId, null, [], Guid.NewGuid(), 0, ct);
        ct.ThrowIfCancellationRequested();
        Log(topicId, answer, null, 0);
        return answer;
    }

    public async Task<QaChangelogAnswer> GetChangelogAsync(long topicId, DateTime? beforeUtc, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ct.ThrowIfCancellationRequested();
        var page = await queries.GetChangelogAsync(topicId, beforeUtc, ct);
        ct.ThrowIfCancellationRequested();
        logger.LogInformation("QA changelog {QaId}: topic={TopicId}, groups={Groups}, rows={Rows}, tokens=0",
            Guid.NewGuid(), topicId, page.Groups.Count, page.Groups.Sum(g => g.Items.Count));
        return new(formatter.Changelog(page), page);
    }

    private async Task<QaAnswer> ChangesAsync(long topicId, QaDateRange? period,
        IReadOnlyList<string> terms, Guid id, int tokens, CancellationToken ct)
    {
        var result = await queries.WhatChangedAsync(topicId, period, terms, ct);
        return new(QaAnswerStatus.Answered, formatter.WhatChanged(result),
            QaQuestionType.WhatChanged, id, tokens, Changes: result);
    }

    private async Task<QaAnswer> FirstAsync(long topicId, IReadOnlyList<string> terms,
        Guid id, int tokens, CancellationToken ct)
    {
        var result = await queries.WhenFirstAsync(topicId, terms, ct);
        return new(QaAnswerStatus.Answered, formatter.WhenFirst(result, terms[0]),
            QaQuestionType.WhenFirst, id, tokens, FirstOccurrence: result);
    }

    private void Log(long topicId, QaAnswer answer, QaDateRange? period, int terms) =>
        logger.LogInformation("QA answer {QaId}: topic={TopicId}, type={Type}, status={Status}, from={From}, to={To}, terms={TermCount}, rows={Rows}, tokens={Tokens}",
            answer.QaId, topicId, answer.Type, answer.Status, period?.From, period?.To, terms,
            answer.Changes?.Items.Count ?? (answer.FirstOccurrence is null ? 0 : 1), answer.TokensUsed);
}
