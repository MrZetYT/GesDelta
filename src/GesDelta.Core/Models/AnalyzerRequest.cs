using GesDelta.Core.Enums;
using System.Text.Json.Serialization;

namespace GesDelta.Core.Models;

public sealed record AnalyzerRequest(
    long ChangeId,
    string Topic,
    [property: JsonConverter(typeof(JsonStringEnumConverter<ChangeKind>))]
    ChangeKind Kind,
    AnalyzerMaterial Material,
    string Text,
    bool TextIsFragment,
    AnalyzerDescription Description,
    IReadOnlyList<AnalyzerExistingClaim> ExistingClaims,
    AnalyzerFeedback? Feedback);

public sealed record AnalyzerMaterial(
    string Title,
    string Url,
    DateTime? PublishedAt);

public sealed record AnalyzerExistingClaim(
    long ClaimId,
    string SectionId,
    string Text);