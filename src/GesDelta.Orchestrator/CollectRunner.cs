using GesDelta.Agents;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public class CollectRunner(
    GesDeltaDbContext db,
    Collector collector,
    IParser parser,
    Detector detector,
    IOptions<SourcesOptions> options,
    RunLifecycle lifecycle)
{
    // Diagnostic entry point used by the existing collect/detect commands.
    public async Task<CollectReport> CollectAsync(
        long topicId, CancellationToken ct)
    {
        var limit = options.Value.MaxNewMaterialsPerRun;
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var runId = await lifecycle.TryStartAsync(topicId, RunTrigger.Manual, ct)
            ?? throw new InvalidOperationException("The topic already has an active Run.");
        var context = new RunContext(runId, topicId, RunTrigger.Manual, limit);

        try
        {
            var report = await CollectIntoRunAsync(context, ct);
            context.Stats.Pending = await lifecycle.CountPendingAsync(topicId, ct);

            var allFailed = report.Sources.Count > 0 && report.Sources.All(r => !r.FetchOk);
            var status = allFailed
                ? RunStatus.Failed
                : context.Stats.Pending == 0 ? RunStatus.NoChanges : RunStatus.Succeeded;

            if (!await lifecycle.FinishAsync(context, status,
                    allFailed ? "all sources failed" : null, ct))
                throw new InvalidOperationException("The Run is no longer Running.");

            return report;
        }
        catch (Exception ex)
        {
            await lifecycle.TryFailAsync(context, ex.Message);
            throw;
        }
    }

    // Pipeline entry point: never creates or closes a Run.
    public async Task<CollectReport> CollectIntoRunAsync(
        RunContext context, CancellationToken ct)
    {
        if (!await db.Runs.AnyAsync(r => r.Id == context.RunId &&
                                        r.TopicId == context.TopicId &&
                                        r.Trigger == context.Trigger &&
                                        r.Status == RunStatus.Running, ct))
            throw new InvalidOperationException("Collection requires an acquired Running Run.");

        var sources = await db.Sources
            .AsNoTracking()
            .Where(s => s.TopicId == context.TopicId && s.Enabled)
            .OrderBy(s => s.Id)
            .ToListAsync(ct);

        var reports = new Dictionary<long, SourceCollectReport>();
        var groups = new List<List<DetectionCandidate>>();
        var detections = new List<MaterialDetectionReport>();

        foreach (var source in sources)
        {
            context.ReportProgress(RunStage.Collecting, $"Collecting {source.Name}.");
            var (report, candidates) = await CollectSourceAsync(source, context, ct);
            context.ReportProgress(RunStage.Collecting, report.FetchOk
                ? $"{source.Name}: {report.Fetched} fetched, {report.ParseFailed} parse errors."
                : $"{source.Name}: failed ({report.FailureReason}).");
            reports.Add(source.Id, report);
            groups.Add(candidates);
            context.Stats.RecordSource(report);
        }

        context.ReportProgress(RunStage.Detecting, "Detecting changes.");
        foreach (var candidate in RoundRobin.Interleave(groups))
        {
            ct.ThrowIfCancellationRequested();
            var result = await detector.DetectAsync(
                candidate.SourceId, context.RunId, candidate.Item, context.NewBudget, ct);

            detections.Add(new MaterialDetectionReport(
                candidate.SourceId,
                reports[candidate.SourceId].SourceName,
                candidate.Item.ExternalId,
                candidate.Item.Title,
                result.Verdict,
                result.ChangeId));

            reports[candidate.SourceId] = ApplyVerdict(
                reports[candidate.SourceId], result.Verdict);
            context.Stats.RecordDetection(result.Verdict);
            if (result.ChangeId is long changeId)
                context.EnqueueChange(changeId);
            context.ReportProgress(RunStage.Detecting,
                $"{reports[candidate.SourceId].SourceName}: {result.Verdict}.", result.ChangeId);
        }

        return new CollectReport(context.RunId,
            sources.Select(s => reports[s.Id]).ToList())
        {
            Detections = detections.AsReadOnly()
        };
    }

    private async Task<(
        SourceCollectReport Report,
        List<DetectionCandidate> Candidates)>
        CollectSourceAsync(
            Source source,
            RunContext context,
            CancellationToken ct)
    {
        var fetch = await collector.CollectAsync(source, ct);

        if (!fetch.Ok)
        {
            return (
                new SourceCollectReport(
                    source.Name,
                    FetchOk: false,
                    FailureReason: fetch.Reason.ToString(),
                    Fetched: 0,
                    ParseFailed: 0,
                    NewMaterials: 0,
                    NewSnapshots: 0,
                    Unchanged: 0),
                []);
        }

        context.ReportProgress(RunStage.Parsing, $"Parsing {source.Name}: {fetch.Items.Count} items.");
        var candidates = new List<DetectionCandidate>();
        var parseFailed = 0;

        foreach (var item in fetch.Items)
        {
            ct.ThrowIfCancellationRequested();

            var parsed = parser.Parse(item, source.Type);

            if (!parsed.Ok)
            {
                parseFailed++;
                continue;
            }

            candidates.Add(new DetectionCandidate(
                source.Id,
                parsed.Item!));
        }

        var ordered = candidates
            .OrderByDescending(c => c.Item.PublishedAt)
            .ToList();

        return (
            new SourceCollectReport(
                source.Name,
                FetchOk: true,
                FailureReason: null,
                Fetched: fetch.Items.Count,
                ParseFailed: parseFailed,
                NewMaterials: 0,
                NewSnapshots: 0,
                Unchanged: 0),
            ordered);
    }

    private static SourceCollectReport ApplyVerdict(
        SourceCollectReport report,
        DetectionVerdict verdict)
    {
        return verdict switch
        {
            DetectionVerdict.New => report with
            {
                NewMaterials = report.NewMaterials + 1
            },

            DetectionVerdict.Updated => report with
            {
                Updated = report.Updated + 1,
                NewSnapshots = report.NewSnapshots + 1
            },

            DetectionVerdict.Noise => report with
            {
                Noise = report.Noise + 1,
                NewSnapshots = report.NewSnapshots + 1
            },

            DetectionVerdict.Unchanged => report with
            {
                Unchanged = report.Unchanged + 1
            },

            DetectionVerdict.ParseError => report with
            {
                ParseFailed = report.ParseFailed + 1
            },

            DetectionVerdict.OverBudget => report with
            {
                OverBudget = report.OverBudget + 1
            },

            _ => throw new ArgumentOutOfRangeException(
                nameof(verdict), verdict, null)
        };
    }

}
