using GesDelta.Core;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;

namespace GesDelta.Agents;

public sealed class DescriptionWriter : IDescriptionWriter
{
    private readonly IClaimIdAllocator _idAllocator;
    private readonly TimeProvider _timeProvider;

    public DescriptionWriter(
        IClaimIdAllocator idAllocator,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(idAllocator);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _idAllocator = idAllocator;
        _timeProvider = timeProvider;
    }

    public async Task<DescriptionWriteResult> ApplyAsync(
        long topicId,
        Change change,
        DescriptionDocument document,
        AnalyzerAttemptResult attempt,
        CriticResult verdict,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(verdict);

        ct.ThrowIfCancellationRequested();

        if (!verdict.Ok ||
            !attempt.IsSuccess ||
            attempt.Response is null)
        {
            throw new InvalidOperationException(
                "Only accepted Analyzer responses can be applied.");
        }

        if (change.Id != attempt.EffectiveRequest.ChangeId)
        {
            throw new InvalidOperationException(
                "Analyzer response belongs to another Change.");
        }

        if (change.Status != ChangeStatus.Pending)
        {
            throw new InvalidOperationException(
                "Only Pending changes can be applied.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            change.Id);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            change.NewSnapshotId);

        ValidateDescriptionContext(document, attempt);

        var response = attempt.Response;

        if (!response.Relevant)
        {
            if (response.Claims.Count != 0 ||
                response.Confirms.Count != 0 ||
                response.Operations.Count != 0)
            {
                throw new InvalidOperationException(
                    "Irrelevant response contains changes.");
            }

            return new DescriptionWriteResult(
                ChangeId: change.Id,
                Document: document,
                NewClaims: [],
                NewEvidence: [],
                TargetStatus: ChangeStatus.Skipped,
                Summary: response.Summary,
                DescriptionChanged: false,
                ConfirmOnly: false);
        }

        if (response.Operations.Count == 0 &&
            response.Confirms.Count == 0)
        {
            throw new InvalidOperationException(
                "Relevant response contains nothing to apply.");
        }

        var knownIds = attempt.EffectiveRequest.ExistingClaims
            .Select(claim => claim.ClaimId)
            .ToHashSet();

        var claimIds = new Dictionary<string, long>(
            StringComparer.Ordinal);

        var claims = new List<Claim>();
        var evidence = new List<ClaimEvidence>();

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // 1. Резервируем реальные идентификаторы Claims.
        foreach (var item in response.Claims)
        {
            ct.ThrowIfCancellationRequested();

            var id = await _idAllocator.ReserveAsync(ct);

            if (id <= 0 || !knownIds.Add(id))
            {
                throw new InvalidOperationException(
                    $"Invalid or duplicate reserved ClaimId: {id}");
            }

            if (!claimIds.TryAdd(item.Ref, id))
            {
                throw new InvalidOperationException(
                    $"Duplicate Claim reference: {item.Ref}");
            }

            claims.Add(new Claim
            {
                Id = id,
                TopicId = topicId,
                CreatedByChangeId = change.Id,
                Text = item.Text,
                CreatedAt = now
            });

            evidence.Add(CreateEvidence(
                id,
                change.NewSnapshotId,
                item.Quote,
                item.QuoteRu));
        }

        // 2. Готовим Evidence для существующих Claims.
        var existingIds = attempt.EffectiveRequest.ExistingClaims
            .Select(claim => claim.ClaimId)
            .ToHashSet();

        foreach (var item in response.Confirms)
        {
            ct.ThrowIfCancellationRequested();

            if (!existingIds.Contains(item.ClaimId))
            {
                throw new InvalidOperationException(
                    $"Unknown confirmed ClaimId: {item.ClaimId}");
            }

            evidence.Add(CreateEvidence(
                item.ClaimId,
                change.NewSnapshotId,
                item.Quote,
                item.QuoteRu));
        }

        // 3. Применяем операции к копии Description.
        var updatedDocument = ApplyOperations(
            document,
            response.Operations,
            claimIds,
            ct);

        // 4. Проверяем целостность ссылок и сохранность текста.
        ValidateClaimReferences(
            updatedDocument,
            knownIds);

        EnsurePreviousContentPreserved(
            document,
            updatedDocument);

        var descriptionChanged =
            response.Operations.Count > 0;

        return new DescriptionWriteResult(
            ChangeId: change.Id,
            Document: updatedDocument,
            NewClaims: claims.AsReadOnly(),
            NewEvidence: evidence.AsReadOnly(),
            TargetStatus: descriptionChanged
                ? ChangeStatus.Done
                : ChangeStatus.Skipped,
            Summary: response.Summary,
            DescriptionChanged: descriptionChanged,
            ConfirmOnly: !descriptionChanged &&
                         response.Confirms.Count > 0);
    }

    private static ClaimEvidence CreateEvidence(
        long claimId,
        long snapshotId,
        string quote,
        string quoteRu) =>
        new()
        {
            ClaimId = claimId,
            SnapshotId = snapshotId,
            QuoteOriginal = quote,
            QuoteRu = quoteRu
        };

    private static DescriptionDocument ApplyOperations(
        DescriptionDocument document,
        IReadOnlyList<AnalyzerOperation> operations,
        IReadOnlyDictionary<string, long> claimIds,
        CancellationToken ct)
    {
        if (operations.Count == 0)
        {
            return document;
        }

        var sections = document.Sections.ToList();

        foreach (var operation in operations)
        {
            ct.ThrowIfCancellationRequested();

            var content = ClaimMarkers.ReplaceLocalMarkers(
                operation.Content,
                claimIds);

            switch (operation.Op)
            {
                case AnalyzerOperationKinds.AddSection:
                {
                    sections.Add(new DescriptionSection(
                        operation.Title
                            ?? throw new InvalidOperationException(
                                "Section title is missing."),
                        content));

                    break;
                }

                case AnalyzerOperationKinds.AppendToSection:
                {
                    var index = sections.FindIndex(section =>
                        section.SectionId == operation.SectionId);

                    if (index < 0)
                    {
                        throw new InvalidOperationException(
                            $"Unknown section: {operation.SectionId}");
                    }

                    var section = sections[index];

                    var updatedText = section.Text.Length == 0
                        ? content
                        : section.Text + "\n\n" + content;

                    sections[index] = new DescriptionSection(
                        section.Title,
                        updatedText);

                    break;
                }

                default:
                    throw new InvalidOperationException(
                        $"Unsupported operation: {operation.Op}");
            }
        }

        return new DescriptionDocument(
            document.Topic,
            sections);
    }

    private static void ValidateDescriptionContext(
        DescriptionDocument document,
        AnalyzerAttemptResult attempt)
    {
        var request = attempt.EffectiveRequest;

        if (!string.Equals(
                document.Topic,
                request.Topic,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Analyzer request belongs to another topic.");
        }

        var current = document.ToAnalyzerDescription();

        if (!current.Sections.SequenceEqual(
                request.Description.Sections))
        {
            throw new InvalidOperationException(
                "Description changed after Analyzer request.");
        }
    }

    private static void ValidateClaimReferences(
        DescriptionDocument document,
        HashSet<long> knownIds)
    {
        foreach (var section in document.Sections)
        {
            if (ClaimMarkers.ContainsLocalMarker(section.Text))
            {
                throw new InvalidOperationException(
                    $"Unresolved local marker in {section.SectionId}.");
            }
        }

        foreach (var id in document.GetClaimIds())
        {
            if (!knownIds.Contains(id))
            {
                throw new InvalidOperationException(
                    $"Description references unknown ClaimId: {id}");
            }
        }
    }

    private static void EnsurePreviousContentPreserved(
        DescriptionDocument previous,
        DescriptionDocument updated)
    {
        if (previous.Topic != updated.Topic ||
            updated.Sections.Count < previous.Sections.Count)
        {
            throw new InvalidOperationException(
                "Previous Description structure was modified.");
        }

        for (var i = 0; i < previous.Sections.Count; i++)
        {
            var oldSection = previous.Sections[i];
            var newSection = updated.Sections[i];

            var textPreserved =
                newSection.Text == oldSection.Text ||
                (oldSection.Text.Length == 0
                    ? true
                    : newSection.Text.StartsWith(
                        oldSection.Text + "\n\n",
                        StringComparison.Ordinal));

            if (oldSection.SectionId != newSection.SectionId ||
                oldSection.Title != newSection.Title ||
                !textPreserved)
            {
                throw new InvalidOperationException(
                    $"Previous section was modified: " +
                    oldSection.SectionId);
            }
        }
    }
}