using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Tests.Support;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GesDelta.Tests;

public class MonitoringEndToEndTests : DbTestBase
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string AddedParagraph =
        "В новой версии описана независимая проверка результатов гибридной системы. " +
        "Символические ограничения применяются после формирования нейронным модулем предварительного ответа. " +
        "Отдельный проверяющий компонент фиксирует нарушения и возвращает объяснение для корректировки решения. " +
        "Этот механизм позволяет воспроизводить последовательность проверок.";

    private string _root = null!;

    [SetUp]
    public void CreateRoot()
    {
        _root = Path.Combine(Path.GetTempPath(), "GesDelta.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteRoot() => Directory.Delete(_root, true);

    // Synthetic RSS response with stable IDs. The Atom response is the existing
    // recorded arXiv fixture. No external network access is required.
    private static string RssFeed(bool changed)
    {
        static XElement Item(string id, string html) => new("item",
            new XElement("title", $"Материал {id}"),
            new XElement("guid", new XAttribute("isPermaLink", "false"), id),
            new XElement("link", $"https://example.com/articles/{id}"),
            new XElement("pubDate", "Sun, 01 Nov 2026 10:00:00 GMT"),
            new XElement("description", html));

        var channel = new XElement("channel",
            new XElement("title", "Test feed"),
            new XElement("link", "https://example.com/"),
            new XElement("description", "Controlled feed"),
            Item("rss-a", "<p>Гибридный подход объединяет нейронное представление с правилами логического вывода.</p>" +
                (changed ? $"<p>{AddedParagraph}</p>" : "")),
            Item("rss-b", "<p>Экспертный компонент использует формализованные правила предметной области для проверки гипотез.</p>"));
        if (changed)
            channel.Add(Item("rss-c", "<p>Новая статья посвящена использованию графов знаний для объяснения результатов интеллектуального агента.</p>"));
        return new XElement("rss", new XAttribute("version", "2.0"), channel).ToString();
    }

    // The response is scripted from the exact request. This tests the plumbing,
    // not the semantic quality of a real LLM or translation.
    private sealed class ScriptedLlm : ILlmClient
    {
        public List<AnalyzerRequest> Requests { get; } = [];
        public bool RejectCalls { get; set; }

        public Task<LlmResult> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (RejectCalls)
                throw new InvalidOperationException("No LLM call was expected.");

            var user = request.User;
            var input = JsonSerializer.Deserialize<AnalyzerRequest>(
                user[user.IndexOf('{')..(user.LastIndexOf('}') + 1)], JsonSerializerOptions.Web)!;
            Requests.Add(input);
            var paragraph = input.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(p => p.Length >= 40);
            var quote = paragraph[..Math.Min(120, paragraph.Length)];
            var statement = $"Тестовое утверждение для изменения {input.ChangeId}.";
            var content = statement + " [[c1]]";
            var operation = input.Description.Sections.Count == 0
                ? new AnalyzerOperation(AnalyzerOperationKinds.AddSection, content, "Гибридные системы")
                : new AnalyzerOperation(AnalyzerOperationKinds.AppendToSection, content,
                    SectionId: input.Description.Sections[0].SectionId);
            var output = new AnalyzerResponse(true, true, "Тестовое изменение.",
                [new AnalyzerClaim("c1", statement, quote, "Тестовый перевод цитаты.")], [], [operation]);
            var json = JsonSerializer.Serialize(output, JsonSerializerOptions.Web);
            return Task.FromResult(new LlmResult(true, json, null, 12, "scripted", json, "stop"));
        }
    }

    private async Task<IHost> BuildHostAsync(HttpClient rss, HttpClient arxiv, Func<ILlmClient> modelFactory)
    {
        await using var db = NewDb();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration.AddJsonFile("cli-appsettings.json", optional: false);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = db.Database.GetConnectionString(),
            ["Storage:RootDir"] = _root,
            ["Logging:Dir"] = Path.Combine(_root, "logs"),
            ["Sources:MaxNewMaterialsPerRun"] = "10",
            ["Orchestration:Llm:MaxTokensPerRun"] = "100000",
            ["Logging:TraceLlm"] = "true"
        });
        builder.AddMonitoring();
        // Replace only the source I/O and LLM boundaries, keeping real agents,
        // DI wiring, PostgreSQL and the file store.
        builder.Services.AddKeyedSingleton<ISourceFetcher>(SourceType.Rss, new RssSourceFetcher(rss));
        builder.Services.AddKeyedSingleton<ISourceFetcher>(SourceType.Arxiv, new ArxivSourceFetcher(arxiv));
        builder.Services.AddSingleton<ILlmClient>(_ => modelFactory());
        return builder.Build();
    }

    private static StartMonitoringRequest Setup() => new(
        "Гибридные интеллектуальные системы", TimeSpan.FromDays(7),
        [new SourceSetup("RSS fixture", SourceType.Rss, "https://example.com/feed", """{"maxItems":3,"fullText":"never"}"""),
         new SourceSetup("arXiv fixture", SourceType.Arxiv, "https://export.arxiv.org/api/query", """{"query":"neurosymbolic","maxItems":3}""")]);

    [Test]
    public async Task ScenariosABC_FacadeCreatesTwoVersions_ThenNoChanges()
    {
        var changed = false;
        using var rss = new HttpClient(new RoutingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(RssFeed(changed))
        }));
        using var arxiv = new HttpClient(new FileResponseHandler(
            Path.Combine(AppContext.BaseDirectory, "Data", "arxiv_neurosymbolic.xml")));
        var model = new ScriptedLlm();
        var modelResolutions = 0;
        using var host = await BuildHostAsync(rss, arxiv, () => { modelResolutions++; return model; });
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IMonitoringService>();
        var topicId = await service.StartMonitoringAsync(Setup(), Ct);
        var initial = await service.GetStatusAsync(topicId, Ct);
        Assert.That(initial.LastRun, Is.Null);
        Assert.That(modelResolutions, Is.Zero, "Setup/status must not construct the LLM client.");

        var events = new List<RunProgress>();
        // A failing presentation subscriber must not prevent later subscribers
        // or change the Run's result.
        service.Progress += _ => throw new InvalidOperationException("test subscriber");
        service.Progress += events.Add;

        // A: five materials, two sources, one atomic version.
        var first = await service.RunNowAsync(topicId, Ct);
        Assert.That(first.Status, Is.EqualTo(RunStatus.Succeeded), first.Error);
        Assert.Multiple(() =>
        {
            Assert.That(first.Stats.New, Is.EqualTo(5));
            Assert.That(first.Stats.Done, Is.EqualTo(5));
            Assert.That(first.Stats.Pending, Is.Zero);
            Assert.That(first.VersionNo, Is.EqualTo(1));
            Assert.That(model.Requests, Has.Count.EqualTo(5));
            Assert.That(events[0].Stage, Is.EqualTo(RunStage.Started));
            Assert.That(events[^1].Stage, Is.EqualTo(RunStage.Finished));
            Assert.That(events.All(e => e.RunId == first.RunId && e.TopicId == topicId), Is.True);
            Assert.That(events.Count(e => e.Stage == RunStage.Analyzing && e.Attempt == 1), Is.EqualTo(5));
            Assert.That(events.Any(e => e.Stage == RunStage.Committing), Is.True);
        });
        var version1Path = Path.Combine(_root, "documents", topicId.ToString(System.Globalization.CultureInfo.InvariantCulture), "description", "v0001.md");
        var oldBytes = await File.ReadAllBytesAsync(version1Path, Ct);
        var firstDoc = DescriptionMarkdown.Parse(await File.ReadAllTextAsync(version1Path, Ct));
        Assert.That(firstDoc.GetClaimIds(), Has.Count.EqualTo(5));
        var afterFirst = await service.GetStatusAsync(topicId, Ct);
        Assert.That(afterFirst.DescriptionVersionNo, Is.EqualTo(1));
        Assert.That(afterFirst.IsRunning, Is.False);
        Assert.That(afterFirst.LastRun!.RunId, Is.EqualTo(first.RunId));
        Assert.That(afterFirst.LastRun!.Trigger, Is.EqualTo(RunTrigger.Manual));

        // B: same sources, one new article and a substantial new paragraph.
        changed = true;
        events.Clear();
        var second = await service.RunNowAsync(topicId, Ct);
        Assert.That(second.Status, Is.EqualTo(RunStatus.Succeeded), second.Error);
        Assert.Multiple(() =>
        {
            Assert.That(second.VersionNo, Is.EqualTo(2));
            Assert.That(second.Stats.New, Is.EqualTo(1));
            Assert.That(second.Stats.Updated, Is.EqualTo(1));
            Assert.That(second.Stats.Done, Is.EqualTo(2));
            Assert.That(second.Stats.Pending, Is.Zero);
            Assert.That(model.Requests, Has.Count.EqualTo(7));
            Assert.That(model.Requests.Skip(5).Single(r => r.Kind == ChangeKind.Updated).Text, Is.EqualTo(AddedParagraph));
            Assert.That(events.All(e => e.RunId == second.RunId), Is.True);
        });
        var version2Path = Path.Combine(Path.GetDirectoryName(version1Path)!, "v0002.md");
        var secondDoc = DescriptionMarkdown.Parse(await File.ReadAllTextAsync(version2Path, Ct));
        Assert.That(await File.ReadAllBytesAsync(version1Path, Ct), Is.EqualTo(oldBytes));
        Assert.That(secondDoc.GetClaimIds(), Has.Count.EqualTo(7));
        foreach (var oldSection in firstDoc.Sections)
            Assert.That(secondDoc.FindSection(oldSection.SectionId)!.Text, Does.StartWith(oldSection.Text));

        // C: identical responses, no new version, no LLM call.
        model.RejectCalls = true;
        var third = await service.RunNowAsync(topicId, Ct);
        Assert.Multiple(() =>
        {
            Assert.That(third.Status, Is.EqualTo(RunStatus.NoChanges), third.Error);
            Assert.That(third.TokensUsed, Is.Zero);
            Assert.That(third.Stats.AnalyzerCalls, Is.Zero);
            Assert.That(third.Stats.Unchanged, Is.EqualTo(6));
            Assert.That(third.VersionNo, Is.Null);
            Assert.That(model.Requests, Has.Count.EqualTo(7));
        });
        var status = await service.GetStatusAsync(topicId, Ct);
        Assert.Multiple(() =>
        {
            Assert.That(status.LastRun!.Status, Is.EqualTo(RunStatus.NoChanges));
            Assert.That(status.LastRun.FinishedAt, Is.Not.Null);
            Assert.That(status.DescriptionVersionNo, Is.EqualTo(2));
            Assert.That(status.PendingChanges, Is.Zero);
            Assert.That(status.IsRunning, Is.False);
        });

        // Verify persistence independently, with a new DbContext.
        await using var db = NewDb();
        var runs = await db.Runs.Where(r => r.TopicId == topicId).OrderBy(r => r.Id).ToListAsync(Ct);
        var changes = await db.Changes.AsNoTracking().Where(c => c.Material!.Source!.TopicId == topicId).ToListAsync(Ct);
        var claims = await db.Claims.AsNoTracking().Where(c => c.TopicId == topicId).ToListAsync(Ct);
        var evidence = await db.ClaimEvidences.AsNoTracking().Include(e => e.Snapshot)
            .Where(e => e.Claim!.TopicId == topicId).ToListAsync(Ct);
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => v.Document!.TopicId == topicId).ToListAsync(Ct);
        Assert.Multiple(() =>
        {
            Assert.That(runs.Select(r => r.Status), Is.EqualTo(new[] { RunStatus.Succeeded, RunStatus.Succeeded, RunStatus.NoChanges }));
            Assert.That(runs.Select(r => r.Trigger), Is.All.EqualTo(RunTrigger.Manual));
            Assert.That(runs.All(r => r.FinishedAt.HasValue), Is.True);
            Assert.That(runs.Select(r => r.TokensUsed), Is.EqualTo(new[] { 60, 24, 0 }));
            Assert.That(changes, Has.Count.EqualTo(7));
            Assert.That(changes.All(c => c.Status == ChangeStatus.Done && c.DoneAt.HasValue), Is.True);
            Assert.That(changes.GroupBy(c => c.DoneAt).Select(g => g.Count()), Is.EquivalentTo(new[] { 5, 2 }));
            Assert.That(claims.Select(c => c.Id), Is.EquivalentTo(secondDoc.GetClaimIds()));
            Assert.That(evidence, Has.Count.EqualTo(7));
            Assert.That(evidence.All(e => e.Snapshot!.CleanText.Contains(e.QuoteOriginal, StringComparison.Ordinal)), Is.True);
            Assert.That(versions.Select(v => v.VersionNo), Is.EquivalentTo(new[] { 1, 2 }));
            Assert.That(versions.Select(v => v.RunId), Is.EquivalentTo(new[] { first.RunId, second.RunId }));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(version1Path)!, "v*.md"), Has.Length.EqualTo(2));
        });
        Assert.That(await db.Materials.CountAsync(m => m.Source!.TopicId == topicId, Ct), Is.EqualTo(6));
        Assert.That(await db.Snapshots.CountAsync(s => s.Material!.Source!.TopicId == topicId, Ct), Is.EqualTo(7));
    }

    [Test]
    public async Task ActiveRun_RejectsSecondLaunch_WithoutCreatingAnotherRun()
    {
        using var rss = new HttpClient(new FakeHttpMessageHandler(RssFeed(false)));
        using var arxiv = new HttpClient(new FileResponseHandler(
            Path.Combine(AppContext.BaseDirectory, "Data", "arxiv_neurosymbolic.xml")));
        var model = new ScriptedLlm { RejectCalls = true };
        using var host = await BuildHostAsync(rss, arxiv, () => model);
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IMonitoringService>();
        var id = await service.StartMonitoringAsync(Setup(), Ct);
        await using var db = NewDb();
        var active = await new RunLifecycle(db, TimeProvider.System).TryStartAsync(id, RunTrigger.Manual, Ct);
        Assert.That(active, Is.Not.Null);
        Assert.ThrowsAsync<InvalidOperationException>(async () => { await service.RunNowAsync(id, Ct); });
        Assert.That(await db.Runs.CountAsync(r => r.TopicId == id, Ct), Is.EqualTo(1));
        Assert.That((await service.GetStatusAsync(id, Ct)).ActiveRunId, Is.EqualTo(active));
        Assert.That(model.Requests, Is.Empty);
    }
}
