using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IQaQueries
{
    Task<QaChangesResult> WhatChangedAsync(long topicId, QaDateRange? period,
        IReadOnlyList<string> terms, CancellationToken ct);

    Task<QaFirstOccurrence?> WhenFirstAsync(long topicId,
        IReadOnlyList<string> terms, CancellationToken ct);

    Task<QaChangelogPage> GetChangelogAsync(long topicId, DateTime? beforeUtc,
        CancellationToken ct);
}
