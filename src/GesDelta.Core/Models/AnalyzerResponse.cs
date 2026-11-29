namespace GesDelta.Core.Models;

public sealed record AnalyzerResponse(
    bool Ok,
    bool Relevant,
    string Summary,
    IReadOnlyList<AnalyzerClaim> Claims,
    IReadOnlyList<AnalyzerConfirm> Confirms,
    IReadOnlyList<AnalyzerOperation> Operations);

public sealed record AnalyzerRejection(
    bool Ok,
    string Reason,
    string RetryHint);