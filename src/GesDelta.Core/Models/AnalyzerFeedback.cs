namespace GesDelta.Core.Models;

public sealed record AnalyzerFeedback(
    int Attempt,
    string Reason,
    string RetryHint);