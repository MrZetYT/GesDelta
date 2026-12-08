using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public enum QaAnswerStatus
{
    Answered, Unknown, Invalid, ModelUnavailable, ExplainDeferred
}

// Answered includes an empty result: absence of data is not a model failure.
public sealed record QaAnswer(QaAnswerStatus Status, string Text,
    QaQuestionType? Type, Guid QaId, int TokensUsed,
    QaChangesResult? Changes = null, QaFirstOccurrence? FirstOccurrence = null);

public sealed record QaChangelogAnswer(string Text, QaChangelogPage Page);
