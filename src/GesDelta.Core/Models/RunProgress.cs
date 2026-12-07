namespace GesDelta.Core.Models;

public enum RunStage
{
    Started,
    LoadingDescription,
    LoadingPending,
    Collecting,
    Parsing,
    Detecting,
    Analyzing,
    Reviewing,
    Committing,
    Finished,
    Interrupted
}

public sealed record RunProgress(
    long RunId,
    long TopicId,
    RunStage Stage,
    string Message,
    long? ChangeId = null,
    int? Attempt = null);
