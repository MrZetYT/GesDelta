using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

// Null period means the latest committed description update.
public sealed record QaDateRange(DateOnly From, DateOnly To);

public sealed record QaQuestion(
    QaQuestionType Type,
    QaDateRange? Period,
    IReadOnlyList<string> Terms);

public enum QaParseStatus { Parsed, Invalid, ModelUnavailable }

public sealed record QaParseResult(
    QaParseStatus Status,
    QaQuestion? Question,
    string? Reason,
    int TokensUsed = 0,
    Guid? QaId = null);

// Wire contract is intentionally separate from validated domain data.
public sealed record QaWireResponse(string Type, QaWireParams Params);
public sealed record QaWireParams(System.Text.Json.JsonElement Period, string[] Terms);
