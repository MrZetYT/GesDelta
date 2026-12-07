using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed class RunContext
{
    private readonly Queue<long> _queue = new();
    private readonly HashSet<long> _queuedIds = new();
    private readonly List<DescriptionWriteResult> _accepted = new();
    private DescriptionDocument? _description;

    public RunContext(long runId, long topicId, RunTrigger trigger, int maxNewMaterials)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(runId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        RunId = runId;
        TopicId = topicId;
        Trigger = trigger;
        NewBudget = new NewMaterialBudget(maxNewMaterials);
    }

    public long RunId { get; }
    public long TopicId { get; }
    public RunTrigger Trigger { get; }
    public NewMaterialBudget NewBudget { get; }
    public RunStats Stats { get; } = new();
    public int TokensUsed { get; private set; }
    public int ExpectedVersionNo { get; private set; }
    public int QueueCount => _queue.Count;
    public event Action<RunProgress>? Progress;

    public void ReportProgress(RunStage stage, string message,
        long? changeId = null, int? attempt = null) =>
        Progress?.Invoke(new RunProgress(RunId, TopicId, stage, message, changeId, attempt));
    public DescriptionDocument Description => _description
        ?? throw new InvalidOperationException("Description has not been initialized.");
    public IReadOnlyList<DescriptionWriteResult> AcceptedResults => _accepted.AsReadOnly();

    public void InitializeDescription(DescriptionDocument document, int versionNo)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegative(versionNo);
        if (_description is not null)
            throw new InvalidOperationException("Description is already initialized.");
        _description = document;
        ExpectedVersionNo = versionNo;
    }

    public void EnqueueChange(long changeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(changeId);
        if (_queuedIds.Add(changeId))
            _queue.Enqueue(changeId);
    }

    public bool TryDequeueChange(out long changeId) => _queue.TryDequeue(out changeId);

    public void AddTokens(int tokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        TokensUsed = checked(TokensUsed + tokens);
    }

    public void Accept(DescriptionWriteResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (_accepted.Any(r => r.ChangeId == result.ChangeId))
            throw new InvalidOperationException("Change result is already accepted.");
        if (!result.DescriptionChanged && !result.ConfirmOnly)
            throw new ArgumentException("Only committable results are accepted.", nameof(result));
        if (!string.Equals(Description.Topic, result.Document.Topic, StringComparison.Ordinal))
            throw new ArgumentException("Description belongs to another topic.", nameof(result));
        _description = result.Document;
        _accepted.Add(result);
    }
}
