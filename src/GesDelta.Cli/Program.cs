using System.Text;
using GesDelta.Cli;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GesDelta.Core.Enums;
using GesDelta.Tools;

Console.OutputEncoding = Encoding.UTF8;

const string usage =
    "Usage:\n" +
    "  setup <path-to-json>\n" +
    "  collect <topicId>\n" +
    "  detect <topicId>\n" +
    "  analyze <changeId>\n" +
    "  doc <topicId>\n" +
    "  run <topicId>\n" +
    "  watch <topicId>\n" +
    "  status <topicId>\n" +
    "  ask <topicId> \"<question>\"\n" +
    "  changes <topicId> [--last | --before <UTC round-trip timestamp>]";

var isQa = args.Length > 0 && args[0] is ("ask" or "changes");
QaCliCommand? qaCommand = null;
if (isQa ? !QaCliCommand.TryParse(args, out qaCommand) :
    args.Length != 2 || args[0] is not (
        "setup" or "collect" or "detect" or "analyze" or "doc" or "run" or "status" or "watch"))
{
    Console.WriteLine(usage);
    return 1;
}

var command = args[0];

long topicId = 0;

if (command != "setup")
{
    if (!long.TryParse(args[1], out topicId) ||
        topicId <= 0)
    {
        Console.Error.WriteLine(
            $"Invalid identifier: '{args[1]}'");

        return 1;
    }
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var appSettings = new HostApplicationBuilderSettings
{
    // QA flags and question text are command arguments, not host configuration.
    Args = isQa || command == "watch" ? [] : args,
    ContentRootPath = AppContext.BaseDirectory,
};

var builder = Host.CreateApplicationBuilder(appSettings);
builder.AddMonitoring();
if (command == "watch")
{
    builder.AddScheduler(topicId, progress => Console.WriteLine(
        $"[Run {progress.RunId}] [{progress.Stage}] {progress.Message}"));
}

using var host = builder.Build();

try
{
    // StartupHostedService migrates the database. Read-only CLI commands must
    // not start it (nor the future scheduler) or perform trace cleanup.
    if (qaCommand is not null)
    {
        await using var qaScope = host.Services.CreateAsyncScope();
        return await qaCommand.ExecuteAsync(
            qaScope.ServiceProvider.GetRequiredService<IMonitoringService>(), Console.Out, cts.Token);
    }

    await host.StartAsync(cts.Token);

    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    logger.LogInformation("Cli started, command: {Command}", command);

    // DbContext scoped, из корневого провайдера его получить нельзя
    using var scope = host.Services.CreateScope();
    var traceStore = scope.ServiceProvider
        .GetRequiredService<LlmTraceStore>();

    try
    {
        var deleted = traceStore.DeleteExpired();

        if (deleted > 0)
        {
            logger.LogInformation(
                "Deleted {Count} expired LLM traces",
                deleted);
        }
    }
    catch (Exception ex)
        when (ex is IOException or UnauthorizedAccessException)
    {
        logger.LogWarning(
            "Unable to clean expired LLM traces.");
    }

    if (command == "watch")
    {
        Console.WriteLine($"Watching topic {topicId}. Press Ctrl+C to stop.");
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, lifetime.ApplicationStopping);
        try { await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return 0;
    }

    if (command == "analyze")
    {
        var analysis = scope.ServiceProvider
            .GetRequiredService<SingleChangeAnalyzer>();

        var result = await analysis.AnalyzeAsync(
            topicId, cts.Token);

        Console.WriteLine($"Run: {result.RunId}");
        Console.WriteLine($"Change: {result.ChangeId}");
        Console.WriteLine($"Status: {result.Status}");

        if (result.VersionNo is int version)
        {
            Console.WriteLine($"Description version: {version}");
        }

        if (result.Error is not null)
        {
            Console.Error.WriteLine(result.Error);
        }

        return result.Error is null ? 0 : 1;
    }

    if (command == "doc")
    {
        var reader = scope.ServiceProvider
            .GetRequiredService<DescriptionReader>();

        var result = await reader.ReadAsync(
            topicId, cts.Token);

        if (result.Version is null)
        {
            Console.WriteLine(
                "Описание появится после первого успешного анализа.");

            return 0;
        }

        Console.WriteLine(
            DescriptionMarkdown.Render(result.Document));

        return 0;
    }
    var service = scope.ServiceProvider.GetRequiredService<IMonitoringService>();

    if (command == "setup")
    {
        var json = await File.ReadAllTextAsync(args[1], cts.Token);
        var request = SetupFile.Parse(json);

        var newTopicId = await service.StartMonitoringAsync(request, cts.Token);

        logger.LogInformation("Topic created, id = {TopicId}", newTopicId);
        Console.WriteLine($"Topic created, id = {newTopicId}");
        return 0;
    }

    if (command == "run")
    {
        void OnProgress(RunProgress progress) => Console.WriteLine(
            $"[Run {progress.RunId}] [{progress.Stage}] {progress.Message}");
        service.Progress += OnProgress;
        try
        {
            var result = await service.RunNowAsync(topicId, cts.Token);
            Console.WriteLine($"Run {result.RunId}: {result.Status}");
            Console.WriteLine($"Tokens: {result.TokensUsed}");
            if (result.VersionNo is int version)
                Console.WriteLine($"Description version: {version}");
            Console.WriteLine(result.Stats.ToJson());
            if (result.Error is not null)
                Console.Error.WriteLine(result.Error);
            return result.Status == RunStatus.Failed ? 1 : 0;
        }
        finally { service.Progress -= OnProgress; }
    }

    if (command == "status")
    {
        var status = await service.GetStatusAsync(topicId, cts.Token);
        Console.WriteLine($"Topic {status.TopicId}: {status.TopicName}");
        Console.WriteLine($"Enabled: {status.Enabled}; interval: {status.CheckInterval}");
        Console.WriteLine(status.IsRunning ? $"Running: {status.ActiveRunId}" : "Idle");
        Console.WriteLine($"Description version: {status.DescriptionVersionNo?.ToString() ?? "none"}");
        Console.WriteLine($"Pending changes: {status.PendingChanges}");
        if (status.LastRun is { } last)
        {
            Console.WriteLine($"Last run: {last.RunId} ({last.Trigger}, {last.Status})");
            Console.WriteLine($"Started (UTC): {last.StartedAt:O}");
            Console.WriteLine($"Finished (UTC): {last.FinishedAt?.ToString("O") ?? "not finished"}");
            Console.WriteLine($"Tokens: {last.TokensUsed}");
            Console.WriteLine(last.StatsJson);
            if (last.Error is not null)
                Console.WriteLine($"Error: {last.Error}");
        }
        else Console.WriteLine("No runs yet.");
        return 0;
    }

    var report = await service.CollectAsync(topicId, cts.Token);

    logger.LogInformation("Collect finished, run = {RunId}", report.RunId);
    PrintReport(report, command == "detect");
    return report.Sources.All(s => !s.FetchOk) ? 1 : 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Отменено.");
    return 1;
}
catch (Npgsql.NpgsqlException ex) when (isQa)
{
    Console.Error.WriteLine($"Database error: {ex.Message}");
    return 1;
}
catch (DbUpdateException ex)
{
    Console.Error.WriteLine($"Database error: {ex.Message}");
    return 1;
}
catch (Exception ex) when (
    ex is FormatException or
        ArgumentException or
        IOException or
        InvalidOperationException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
finally
{
    if (!isQa) await host.StopAsync();
}

static void PrintReport(
    CollectReport report,
    bool detailed)
{
    Console.WriteLine($"Run {report.RunId}");

    if (detailed)
    {
        Console.WriteLine("\nDetection results:");

        foreach (var item in report.Detections)
        {
            var change = item.ChangeId is long id
                ? $" (change #{id})"
                : "";

            Console.WriteLine(
                $"  [{item.Verdict,-10}] " +
                $"{item.SourceName}: {item.Title}{change}");
        }
    }

    Console.WriteLine("\nSources:");

    foreach (var s in report.Sources)
    {
        if (!s.FetchOk)
        {
            Console.WriteLine(
                $"  {s.SourceName}: FAILED ({s.FailureReason})");

            continue;
        }

        Console.WriteLine(
            $"  {s.SourceName}: " +
            $"{s.Fetched} fetched, " +
            $"{s.NewMaterials} new, " +
            $"{s.Updated} updated, " +
            $"{s.Noise} noise, " +
            $"{s.Unchanged} unchanged, " +
            $"{s.ParseFailed} parse errors, " +
            $"{s.OverBudget} over budget");
    }

    Console.WriteLine("\nTotal:");

    Console.WriteLine(
        $"  Fetched:     {report.Sources.Sum(s => s.Fetched)}\n" +
        $"  New:         {report.Sources.Sum(s => s.NewMaterials)}\n" +
        $"  Updated:     {report.Sources.Sum(s => s.Updated)}\n" +
        $"  Noise:       {report.Sources.Sum(s => s.Noise)}\n" +
        $"  Unchanged:   {report.Sources.Sum(s => s.Unchanged)}\n" +
        $"  ParseError:  {report.Sources.Sum(s => s.ParseFailed)}\n" +
        $"  OverBudget:  {report.Sources.Sum(s => s.OverBudget)}");
}
