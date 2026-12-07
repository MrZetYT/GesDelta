using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed record RunResult(
    long RunId,
    RunStatus Status,
    RunStats Stats,
    int TokensUsed,
    int? VersionNo = null,
    string? Error = null);
