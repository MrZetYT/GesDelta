namespace GesDelta.Core.Models;

public sealed record AnalyzerClaim(
    string Ref,
    string Text,
    string Quote,
    string QuoteRu);

public sealed record AnalyzerConfirm(
    long ClaimId,
    string Quote,
    string QuoteRu);