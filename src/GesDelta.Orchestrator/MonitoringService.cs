using System.Text.Json;
using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Storage;
using GesDelta.Core.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public class MonitoringService(
    GesDeltaDbContext db,
    CollectRunner collect,
    IServiceScopeFactory scopeFactory,
    ILogger<MonitoringService>? logger = null) : IMonitoringService
{
    public event Action<RunProgress>? Progress;

    public Task<RunResult> RunNowAsync(long topicId, CancellationToken ct) =>
        RunAsync(topicId, RunTrigger.Manual, ct);

    // Scheduled and CatchUp calls can reuse this entry point at stage 6.
    internal async Task<RunResult> RunAsync(long topicId, RunTrigger trigger, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var lifecycle = services.GetRequiredService<RunLifecycle>();
        var limit = services.GetRequiredService<IOptions<SourcesOptions>>().Value.MaxNewMaterialsPerRun;
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        // Resolve dependencies before acquiring the database lock.
        var pipeline = services.GetRequiredService<IRunPipeline>();
        var runId = await lifecycle.TryStartAsync(topicId, trigger, ct)
            ?? throw new InvalidOperationException("The topic already has an active Run.");
        var context = new RunContext(runId, topicId, trigger, limit);
        context.Progress += PublishProgress;
        try
        {
            context.ReportProgress(RunStage.Started, $"Monitoring started ({trigger}).");
            var result = await pipeline.ExecuteAsync(context, ct);
            context.ReportProgress(RunStage.Finished, $"Run finished: {result.Status}.");
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            context.ReportProgress(RunStage.Interrupted, "Run interrupted.");
            throw;
        }
        catch (Exception ex)
        {
            // Covers errors outside the pipeline's own guarded execution.
            logger?.LogError(ex, "Run {RunId} failed outside the pipeline", runId);
            await lifecycle.TryFailAsync(context, "pipeline_failed");
            context.ReportProgress(RunStage.Finished, "Run failed.");
            return new RunResult(runId, RunStatus.Failed, context.Stats, context.TokensUsed,
                Error: "pipeline_failed");
        }
        finally
        {
            context.Progress -= PublishProgress;
        }
    }

    public async Task<MonitoringStatus> GetStatusAsync(long topicId, CancellationToken ct)
    {
        var topic = await db.Topics.AsNoTracking().SingleOrDefaultAsync(t => t.Id == topicId, ct)
            ?? throw new ArgumentException($"Topic {topicId} not found", nameof(topicId));
        var last = await db.Runs.AsNoTracking().Where(r => r.TopicId == topicId)
            .OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => new RunSummary(r.Id, r.Trigger, r.Status, r.StartedAt, r.FinishedAt,
                r.TokensUsed, r.Stats, r.Error)).FirstOrDefaultAsync(ct);
        var active = await db.Runs.AsNoTracking()
            .Where(r => r.TopicId == topicId && r.Status == RunStatus.Running)
            .Select(r => (long?)r.Id).SingleOrDefaultAsync(ct);
        var version = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.Document!.TopicId == topicId && v.Document.Kind == DocumentKind.Description)
            .MaxAsync(v => (int?)v.VersionNo, ct);
        var pending = await db.Changes.CountAsync(c => c.Status == ChangeStatus.Pending &&
            c.Material!.Source!.TopicId == topicId, ct);
        return new MonitoringStatus(topic.Id, topic.Name, topic.Enabled, topic.CheckInterval,
            active, last, version, pending);
    }

    public async Task<DescriptionSnapshot> GetDescriptionAsync(long topicId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ct.ThrowIfCancellationRequested();
        // Like QA, Description is a read of committed data in an independent scope.
        await using var scope = scopeFactory.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<DescriptionReader>();
        var result = await reader.ReadAsync(topicId, ct);
        return new DescriptionSnapshot(result.Document, result.Version?.VersionNo);
    }

    public Task<QaAnswer> AskAsync(long topicId, string question, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        return ReadQaAsync(topicId, (agent, token) => agent.AskAsync(topicId, question, token), ct);
    }

    public Task<QaAnswer> GetChangesSinceLastRunAsync(long topicId, CancellationToken ct) =>
        ReadQaAsync(topicId, (agent, token) => agent.GetChangesSinceLastRunAsync(topicId, token), ct);

    public Task<QaChangelogAnswer> GetChangelogAsync(long topicId, DateTime? beforeUtc, CancellationToken ct)
    {
        if (beforeUtc is { Kind: not DateTimeKind.Utc })
            throw new ArgumentException("Changelog cursor must be UTC.", nameof(beforeUtc));
        return ReadQaAsync(topicId, (agent, token) => agent.GetChangelogAsync(topicId, beforeUtc, token), ct);
    }

    private async Task<T> ReadQaAsync<T>(long topicId, Func<QaAgent, CancellationToken, Task<T>> read,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ct.ThrowIfCancellationRequested();
        // Independent DbContext per call, even when this facade is shared with a Run.
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var qaDb = services.GetRequiredService<GesDeltaDbContext>();
        if (!await qaDb.Topics.AsNoTracking().AnyAsync(t => t.Id == topicId, ct))
            throw new ArgumentException($"Topic {topicId} not found", nameof(topicId));
        return await read(services.GetRequiredService<QaAgent>(), ct);
    }

    private void PublishProgress(RunProgress progress)
    {
        var handlers = Progress;
        if (handlers is null)
            return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try { ((Action<RunProgress>)handler)(progress); }
            catch (Exception ex)
            {
                // Presentation failures must not interrupt monitoring.
                logger?.LogWarning(ex, "Progress subscriber failed for Run {RunId}", progress.RunId);
            }
        }
    }

    public async Task<long> StartMonitoringAsync(StartMonitoringRequest request, CancellationToken ct)
    {
        Validate(request);

        var topic = new Topic
        {
            Name = request.TopicName,
            CheckInterval = request.CheckInterval,
            Enabled = true
        };

        var sources = request.Sources.Select(s => new Source
        {
            Topic = topic,
            Name = s.Name,
            Type = s.Type,
            Url = s.Url,
            Config = s.ConfigJson ?? "{}",
            Enabled = true
        });

        var document = new Document { Topic = topic, Kind = DocumentKind.Description };

        db.Add(topic);
        db.AddRange(sources);
        db.Add(document);

        await db.SaveChangesAsync(ct);

        return topic.Id;
    }
    
    public Task<CollectReport> CollectAsync(long topicId, CancellationToken ct) =>
        collect.CollectAsync(topicId, ct);

    private static void Validate(StartMonitoringRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.TopicName))
            throw new ArgumentException("Topic name must not be empty");

        if (request.CheckInterval <= TimeSpan.Zero)
            throw new ArgumentException("Check interval must be greater than zero");

        if (request.Sources.Count is < 1 or > 5)
            throw new ArgumentException($"Sources count must be 1..5, got {request.Sources.Count}");

        foreach (var source in request.Sources)
        {
            if (string.IsNullOrWhiteSpace(source.Name))
                throw new ArgumentException("Source name must not be empty");

            if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException($"Source '{source.Name}': URL must be absolute http(s)");

            if (source.ConfigJson is not null)
            {
                try { JsonDocument.Parse(source.ConfigJson).Dispose(); }
                catch (JsonException)
                {
                    throw new ArgumentException($"Source '{source.Name}': config is not valid JSON");
                }
            }
        }
    }
}
