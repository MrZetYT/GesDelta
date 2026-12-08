using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Storage;
using GesDelta.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

[TestFixture]
public class PostgresQaQueriesTests : DbTestBase
{
    private static readonly DateTime Day = new(2026, 10, 9, 0, 0, 0, DateTimeKind.Utc);
    private sealed class UtcTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
    private static readonly CancellationToken Ct = CancellationToken.None;

    private async Task<Seed> PrepareAsync()
    {
        var seed = await SeedAsync();
        await using var db = NewDb();
        var run = await db.Runs.SingleAsync(r => r.Id == seed.RunId);
        run.StartedAt = Day.AddDays(-3);
        run.FinishedAt = Day.AddDays(-2);
        run.Status = RunStatus.Succeeded;
        await db.SaveChangesAsync();
        return seed;
    }

    private async Task<Seed> RunAsync(Seed seed, DateTime started, RunStatus status)
    {
        await using var db = NewDb();
        var run = new Run { TopicId = seed.TopicId, StartedAt = started,
            FinishedAt = status == RunStatus.Running ? null : started.AddMinutes(1),
            Trigger = RunTrigger.Manual, Status = status };
        db.Runs.Add(run);
        await db.SaveChangesAsync();
        return seed with { RunId = run.Id };
    }

    private async Task<Change> AddAsync(Seed seed, DateTime? doneAt,
        string text = "unrelated", string summary = "ordinary", string title = "Article",
        ChangeStatus status = ChangeStatus.Done, DateTime? fetched = null,
        DateTime? published = null, string? raw = null)
    {
        await using var db = NewDb();
        var id = Guid.NewGuid().ToString("N");
        var material = new Material { SourceId = seed.SourceId, ExternalId = id,
            Title = title, Url = "https://example.com/" + id, PublishedAt = published,
            FirstSeenAt = Day.AddDays(-7), LastSeenAt = Day };
        var snapshot = new Snapshot { Material = material, RunId = seed.RunId,
            FetchedAt = fetched ?? Day.AddDays(-5), RawText = raw ?? text,
            CleanText = text, ContentHash = id };
        var change = new Change { Material = material, NewSnapshot = snapshot,
            RunId = seed.RunId, Kind = ChangeKind.New, Status = status,
            CreatedAt = Day.AddDays(-10), DoneAt = doneAt, Summary = summary };
        db.Changes.Add(change);
        await db.SaveChangesAsync();
        return change;
    }

    [Test]
    public async Task WhatChanged_HalfOpenRangeDoneOnlyTopicOnlyAndTotalBeforeLimit()
    {
        var seed = await PrepareAsync();
        var other = await PrepareAsync();
        await AddAsync(seed, Day.AddTicks(-10));
        var included = new List<long>();
        for (int i = 0; i < 12; i++)
            included.Add((await AddAsync(seed, Day.AddMinutes(i))).Id);
        await AddAsync(seed, Day.AddDays(1));
        await AddAsync(seed, Day, status: ChangeStatus.Pending);
        await AddAsync(seed, Day, status: ChangeStatus.Failed);
        await AddAsync(seed, Day, status: ChangeStatus.Skipped);
        await AddAsync(other, Day);
        await using var db = NewDb();
        var sut = new PostgresQaQueries(db, new UtcTime());
        var result = await sut.WhatChangedAsync(seed.TopicId,
            new(new(2026, 10, 9), new(2026, 10, 9)), [], Ct);
        Assert.That(result.Total, Is.EqualTo(12));
        Assert.That(result.Items.Select(i => i.ChangeId), Is.EqualTo(included.AsEnumerable().Reverse().Take(10)));
        Assert.That(result.Items.All(i => i.DoneAtUtc.Kind == DateTimeKind.Utc), Is.True);
        Assert.That(db.ChangeTracker.Entries(), Is.Empty);
    }

    [Test]
    public async Task WhatChanged_SearchesSummaryTitleAndCleanText_OrsTerms()
    {
        var seed = await PrepareAsync();
        var summary = await AddAsync(seed, Day, summary: "ГРАФ ЗНАНИЙ в описании");
        var title = await AddAsync(seed, Day, title: "Knowledge graph paper");
        var snapshot = await AddAsync(seed, Day, text: "A knowledge graph method");
        await AddAsync(seed, Day, text: "knowledge unrelated graph");
        await AddAsync(seed, Day, raw: "knowledge graph");
        await using var db = NewDb();
        var result = await new PostgresQaQueries(db, new UtcTime()).WhatChangedAsync(
            seed.TopicId, null, ["граф знаний", "knowledge graph"], Ct);
        Assert.That(result.Total, Is.EqualTo(3));
        Assert.That(result.Items.Select(i => i.ChangeId), Is.EqualTo(new[] { summary.Id, title.Id, snapshot.Id }));
    }

    [Test]
    public async Task WhatChanged_LikeWildcardsAreLiteralAndSqlInputIsData()
    {
        var seed = await PrepareAsync();
        var literal = await AddAsync(seed, Day, summary: @"x%_\y");
        await AddAsync(seed, Day, summary: "xABBy");
        await using var db = NewDb();
        var sut = new PostgresQaQueries(db, new UtcTime());
        var result = await sut.WhatChangedAsync(seed.TopicId, null, [@"x%_\y"], Ct);
        Assert.That(result.Items.Select(i => i.ChangeId), Is.EqualTo(new[] { literal.Id }));
        var injection = await sut.WhatChangedAsync(seed.TopicId, null, ["'; DROP TABLE changes; --"], Ct);
        Assert.That(injection.Total, Is.Zero);
        Assert.That(await db.Changes.CountAsync(c => c.RunId == seed.RunId), Is.EqualTo(2));
    }

    [Test]
    public async Task SinceLastRun_SelectsLatestCommitBeforeFilter_AndReportsLaterNoChanges()
    {
        var seed = await PrepareAsync();
        await AddAsync(seed, Day.AddDays(-1), text: "quantum computing");
        var update = await RunAsync(seed, Day, RunStatus.Succeeded);
        var a = await AddAsync(update, Day.AddMinutes(1));
        var b = await AddAsync(update, Day.AddMinutes(1));
        await RunAsync(seed, Day.AddDays(1), RunStatus.NoChanges);
        await RunAsync(seed, Day.AddDays(2), RunStatus.Running);
        await using var db = NewDb();
        var sut = new PostgresQaQueries(db, new UtcTime());
        var all = await sut.WhatChangedAsync(seed.TopicId, null, [], Ct);
        Assert.That(all.LastDoneAtUtc, Is.EqualTo(Day.AddMinutes(1)));
        Assert.That(all.LastRun!.Status, Is.EqualTo(RunStatus.NoChanges));
        Assert.That(all.Items.Select(i => i.ChangeId), Is.EqualTo(new[] { a.Id, b.Id }));
        var filtered = await sut.WhatChangedAsync(seed.TopicId, null, ["quantum computing"], Ct);
        Assert.That(filtered.Total, Is.Zero);
        Assert.That(filtered.LastDoneAtUtc, Is.EqualTo(all.LastDoneAtUtc));
    }

    [Test]
    public async Task SinceLastRun_NoDescriptionUpdate_ReturnsEmpty()
    {
        var seed = await PrepareAsync();
        await AddAsync(seed, null, status: ChangeStatus.Pending);
        await using var db = NewDb();
        var result = await new PostgresQaQueries(db, new UtcTime()).WhatChangedAsync(seed.TopicId, null, [], Ct);
        Assert.That(result.Total, Is.Zero);
        Assert.That(result.LastDoneAtUtc, Is.Null);
        Assert.That(result.Items, Is.Empty);
    }

    [Test]
    public async Task WhenFirst_PrioritizesRunThenPublicationThenSnapshotId()
    {
        var seed = await PrepareAsync();
        var other = await PrepareAsync();
        await AddAsync(other, Day, text: "knowledge graph", published: Day.AddYears(-3));
        await AddAsync(seed, Day, text: "knowledge graph", published: Day.AddYears(-1));
        var expected = await AddAsync(seed, null, text: "knowledge graph",
            status: ChangeStatus.Pending, fetched: Day, published: Day.AddYears(-2));
        await AddAsync(seed, Day, text: "knowledge graph", published: Day.AddYears(-2));
        var later = await RunAsync(seed, Day.AddDays(1), RunStatus.Succeeded);
        await AddAsync(later, Day.AddDays(2), text: "knowledge graph", published: Day.AddYears(-5));
        await using var db = NewDb();
        var sut = new PostgresQaQueries(db, new UtcTime());
        var hit = await sut.WhenFirstAsync(seed.TopicId, ["граф знаний", "knowledge graph"], Ct);
        Assert.That(hit, Is.Not.Null);
        Assert.That(hit!.SnapshotId, Is.EqualTo(expected.NewSnapshotId));
        Assert.That(hit.PublishedAtUtc, Is.EqualTo(Day.AddYears(-2)));
        Assert.That(hit.FetchedAtUtc, Is.EqualTo(Day));
        Assert.That(await sut.WhenFirstAsync(seed.TopicId, ["missing concept"], Ct), Is.Null);
    }

    [Test]
    public async Task WhenFirst_UnknownPublicationDatePreserved()
    {
        var seed = await PrepareAsync();
        await AddAsync(seed, Day, text: "neurosymbolic", fetched: Day);
        await using var db = NewDb();
        var hit = await new PostgresQaQueries(db, new UtcTime()).WhenFirstAsync(seed.TopicId, ["neurosymbolic"], Ct);
        Assert.That(hit, Is.Not.Null);
        Assert.That(hit!.PublishedAtUtc, Is.Null);
        Assert.That(hit.FetchedAtUtc, Is.EqualTo(Day));
    }

    [Test]
    public async Task Changelog_PaginatesWholeGroups_NoDuplicatesOrForeignRows()
    {
        var seed = await PrepareAsync();
        var other = await PrepareAsync();
        var old = await AddAsync(seed, Day.AddDays(-1));
        var a = await AddAsync(seed, Day);
        var b = await AddAsync(seed, Day);
        await AddAsync(seed, Day, status: ChangeStatus.Failed);
        await AddAsync(other, Day);
        var latest = await AddAsync(seed, Day.AddDays(1));
        await using var db = NewDb();
        var sut = new PostgresQaQueries(db, new UtcTime(), groupsPerPage: 2);
        var page1 = await sut.GetChangelogAsync(seed.TopicId, null, Ct);
        Assert.That(page1.Groups.Select(g => g.DoneAtUtc), Is.EqualTo(new[] { Day.AddDays(1), Day }));
        Assert.That(page1.Groups.SelectMany(g => g.Items).Select(i => i.ChangeId), Is.EqualTo(new[] { latest.Id, a.Id, b.Id }));
        Assert.That(page1.NextBeforeUtc, Is.EqualTo(Day));
        var page2 = await sut.GetChangelogAsync(seed.TopicId, page1.NextBeforeUtc, Ct);
        Assert.That(page2.Groups.Single().Items.Single().ChangeId, Is.EqualTo(old.Id));
        Assert.That(page2.NextBeforeUtc, Is.Null);
        var empty = await sut.GetChangelogAsync(seed.TopicId, Day.AddDays(-1), Ct);
        Assert.That(empty.Groups, Is.Empty);
        Assert.That(empty.NextBeforeUtc, Is.Null);
    }

    [Test]
    public async Task Queries_UseIndependentScopeAndDoNotSeeUncommittedChanges()
    {
        var seed = await PrepareAsync();
        var change = await AddAsync(seed, null, text: "concept", status: ChangeStatus.Pending);
        await using var writer = NewDb();
        await using var reader = NewDb();
        var sut = new PostgresQaQueries(reader, new UtcTime());
        var before = await writer.Changes.AsNoTracking().SingleAsync(c => c.Id == change.Id);
        await using (var tx = await writer.Database.BeginTransactionAsync())
        {
            var tracked = await writer.Changes.SingleAsync(c => c.Id == change.Id);
            tracked.Status = ChangeStatus.Done;
            tracked.DoneAt = Day;
            await writer.SaveChangesAsync();
            var during = await sut.WhatChangedAsync(seed.TopicId, null, [], Ct);
            Assert.That(during.Total, Is.Zero);
            await tx.CommitAsync();
        }
        var after = await sut.WhatChangedAsync(seed.TopicId, null, [], Ct);
        Assert.That(after.Total, Is.EqualTo(1));
        await sut.WhenFirstAsync(seed.TopicId, ["concept"], Ct);
        await sut.GetChangelogAsync(seed.TopicId, null, Ct);
        await using var verify = NewDb();
        var saved = await verify.Changes.AsNoTracking().SingleAsync(c => c.Id == change.Id);
        Assert.That(saved.Status, Is.EqualTo(ChangeStatus.Done));
        Assert.That(saved.DoneAt, Is.EqualTo(Day));
        Assert.That(saved.Summary, Is.EqualTo(before.Summary));
        Assert.That(await verify.Changes.CountAsync(c => c.RunId == seed.RunId), Is.EqualTo(1));
        Assert.That(reader.ChangeTracker.Entries(), Is.Empty);
    }
}
