using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed record DescriptionWriteResult(
    long ChangeId,
    DescriptionDocument Document,
    IReadOnlyList<Claim> NewClaims,
    IReadOnlyList<ClaimEvidence> NewEvidence,
    ChangeStatus TargetStatus,
    string Summary,
    bool DescriptionChanged,
    bool ConfirmOnly);