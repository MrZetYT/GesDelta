using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed record QaChangeItem(long ChangeId, DateTime DoneAtUtc,
    ChangeKind Kind, string? Summary, string Title, string Url);

public sealed record QaLastRun(RunStatus Status, DateTime StartedAtUtc,
    DateTime? FinishedAtUtc);

public sealed record QaChangesResult(QaDateRange? Period,
    IReadOnlyList<string> Terms, DateTime? LastDoneAtUtc, QaLastRun? LastRun,
    long Total, IReadOnlyList<QaChangeItem> Items);

public sealed record QaFirstOccurrence(long SnapshotId, string Title, string Url,
    DateTime FetchedAtUtc, DateTime? PublishedAtUtc);

public sealed record QaChangelogGroup(DateTime DoneAtUtc, IReadOnlyList<QaChangeItem> Items);

// Pass NextBeforeUtc back unchanged to request the next page. Null means end.
public sealed record QaChangelogPage(IReadOnlyList<QaChangelogGroup> Groups,
    DateTime? NextBeforeUtc);
