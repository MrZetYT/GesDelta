using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Support;
using GesDelta.Tests.Fakes;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GesDelta.Tests;

[TestFixture]
public class QaFacadeTests : DbTestBase
{
    private static readonly DateTime Day = new(2026, 10, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class UtcTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => new(Day);
    }

    private IHost BuildHost(Func<IQaQuestionParser>? parserFactory = null, ILlmClient? llm = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<TimeProvider>(new UtcTime());
        builder.Services.AddScoped<GesDeltaDbContext>(_ => NewDb());
        builder.Services.AddOptions<LlmOptions>();
        builder.Services.AddSingleton<ILlmClient>(_ => llm ?? throw new InvalidOperationException("Unexpected LLM resolution."));
        builder.Services.AddSingleton(sp => new LlmTraceStore(
            new LlmTraceOptions { Dir = Path.GetTempPath(), TraceLlm = false },
            sp.GetRequiredService<TimeProvider>()));
        builder.AddQa();
        if (parserFactory is not null)
            builder.Services.AddScoped<IQaQuestionParser>(_ => parserFactory());
        return builder.Build();
    }

    private static Change AddChange(GesDeltaDbContext db, Seed seed, DateTime done, string title)
    {
        var external = Guid.NewGuid().ToString("N");
        var material = new Material { SourceId = seed.SourceId, ExternalId = external,
            Title = title, Url = "https://example.com/" + external, PublishedAt = Day.AddDays(-3),
            FirstSeenAt = Day.AddDays(-2), LastSeenAt = Day };
        var snapshot = new Snapshot { Material = material, RunId = seed.RunId,
            FetchedAt = Day.AddDays(-2), RawText = "knowledge graph", CleanText = "knowledge graph", ContentHash = external };
        var change = new Change { Material = material, NewSnapshot = snapshot,
            RunId = seed.RunId, Kind = ChangeKind.New, Status = ChangeStatus.Done,
            CreatedAt = Day.AddDays(-1), DoneAt = done, Summary = "Новый факт" };
        db.Changes.Add(change);
        return change;
    }

    [Test]
    public async Task Facade_Ask_UsesRealQueriesAndNoRunWrites()
    {
        var seed = await SeedAsync();
        await using var outer = NewDb();
        var change = AddChange(outer, seed, Day, "Article");
        await outer.SaveChangesAsync();
        var client = new FakeLlmClient(
            new LlmResult(true, """{"type":"WhatChanged","params":{"period":{"from":"2026-10-09","to":"2026-10-09"},"terms":["knowledge graph"]}}""", null, 123, "fake"),
            new LlmResult(true, """{"type":"WhatChanged","params":{"period":{"from":"2026-10-08","to":"2026-10-08"},"terms":[]}}""", null, 25, "fake"),
            new LlmResult(true, """{"type":"WhenFirst","params":{"period":null,"terms":["knowledge graph"]}}""", null, 15, "fake"));
        using var host = BuildHost(llm: client);
        var service = new MonitoringService(outer, null!, host.Services.GetRequiredService<IServiceScopeFactory>());
        var answer = await service.AskAsync(seed.TopicId, "Что нового?", Ct);
        Assert.That(answer.Status, Is.EqualTo(QaAnswerStatus.Answered));
        Assert.That(answer.TokensUsed, Is.EqualTo(123));
        Assert.That(answer.Changes!.Items.Single().ChangeId, Is.EqualTo(change.Id));
        Assert.That(answer.Text, Does.Contain("09.10.2026"));
        Assert.That(answer.Text, Does.Contain(change.Material!.Url));
        Assert.That(client.CallCount, Is.EqualTo(1));
        var empty = await service.AskAsync(seed.TopicId, "Что было вчера?", Ct);
        Assert.That(empty.Text, Is.EqualTo("За этот период изменений в данных нет."));
        Assert.That(client.CallCount, Is.EqualTo(2));
        var first = await service.AskAsync(seed.TopicId, "Когда впервые встретился граф знаний?", Ct);
        Assert.That(first.FirstOccurrence!.SnapshotId, Is.EqualTo(change.NewSnapshotId));
        Assert.That(first.Text, Does.Contain(change.Material.Url));
        Assert.That(first.Text, Does.Contain("не обязательно первое появление в мире"));
        Assert.That(client.CallCount, Is.EqualTo(3));
        await using var check = NewDb();
        Assert.That(await check.Runs.CountAsync(r => r.TopicId == seed.TopicId), Is.EqualTo(1));
        Assert.That((await check.Runs.SingleAsync(r => r.Id == seed.RunId)).Status, Is.EqualTo(RunStatus.Running));
        Assert.That(await check.Changes.CountAsync(c => c.RunId == seed.RunId), Is.EqualTo(1));
        Assert.That((await check.Changes.SingleAsync(c => c.Id == change.Id)).Status, Is.EqualTo(ChangeStatus.Done));
    }

    [Test]
    public async Task Facade_ConcurrentShortcutAndJournal_ReadCommittedStateWithoutResolvingParser()
    {
        var seed = await SeedAsync();
        await using var writer = NewDb();
        var old = AddChange(writer, seed, Day, "Old committed article");
        await writer.SaveChangesAsync();
        using var host = BuildHost(() => throw new InvalidOperationException("Unexpected parser resolution."));
        var service = new MonitoringService(writer, null!, host.Services.GetRequiredService<IServiceScopeFactory>());
        await using var tx = await writer.Database.BeginTransactionAsync(Ct);
        var next = AddChange(writer, seed, Day.AddDays(1), "Uncommitted article");
        await writer.SaveChangesAsync(Ct);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var shortcut = service.GetChangesSinceLastRunAsync(seed.TopicId, timeout.Token);
        var journal = service.GetChangelogAsync(seed.TopicId, null, timeout.Token);
        await Task.WhenAll(shortcut, journal);
        var first = await shortcut;
        var page = await journal;
        Assert.That(first.TokensUsed, Is.Zero);
        Assert.That(first.Changes!.Items.Select(x => x.ChangeId), Is.EqualTo(new[] { old.Id }));
        Assert.That(page.Page.Groups.SelectMany(g => g.Items).Select(x => x.ChangeId), Is.EqualTo(new[] { old.Id }));
        await tx.CommitAsync(Ct);
        var after = await service.GetChangesSinceLastRunAsync(seed.TopicId, timeout.Token);
        Assert.That(after.Changes!.Items.Select(x => x.ChangeId), Is.EqualTo(new[] { next.Id }));
        await using var check = NewDb();
        Assert.That(await check.Runs.CountAsync(r => r.TopicId == seed.TopicId), Is.EqualTo(1));
        Assert.That(await check.Changes.CountAsync(c => c.RunId == seed.RunId), Is.EqualTo(2));
    }

    [Test]
    public void Facade_UnknownTopic_FailsBeforeParserResolution()
    {
        using var host = BuildHost(() => throw new InvalidOperationException("Unexpected parser resolution."));
        var service = new MonitoringService(null!, null!, host.Services.GetRequiredService<IServiceScopeFactory>());
        var error = Assert.ThrowsAsync<ArgumentException>(() => service.AskAsync(long.MaxValue, "q", Ct));
        Assert.That(error!.Message, Does.Contain("not found"));
    }
}
