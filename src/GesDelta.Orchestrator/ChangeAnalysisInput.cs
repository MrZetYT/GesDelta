using GesDelta.Core;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Orchestrator;

internal sealed class ChangeAnalysisInput(GesDeltaDbContext db, ISignificanceJudge significanceJudge)
{
    public async Task<IReadOnlyList<AnalyzerExistingClaim>>
        LoadExistingClaimsAsync(
            long topicId,
            DescriptionDocument document,
            CancellationToken ct,
            IEnumerable<Claim>? pendingClaims = null)
    {
        var claims = await db.Claims
            .AsNoTracking()
            .Where(c => c.TopicId == topicId)
            .ToListAsync(ct);

        if (pendingClaims is not null)
            claims.AddRange(pendingClaims);

        var sectionByClaim = new Dictionary<long, string>();

        foreach (var section in document.Sections)
        {
            foreach (var id in ClaimMarkers.ExtractIds(section.Text))
            {
                sectionByClaim.TryAdd(id, section.SectionId);
            }
        }

        var existingIds = claims
            .Select(c => c.Id)
            .ToHashSet();

        if (sectionByClaim.Keys.Any(
                id => !existingIds.Contains(id)))
        {
            throw new InvalidOperationException(
                "Description contains an unknown Claim marker.");
        }

        return claims.Select(claim =>
        {
            if (!sectionByClaim.TryGetValue(
                    claim.Id, out var sectionId))
            {
                throw new InvalidOperationException(
                    $"Claim {claim.Id} is missing from Description.");
            }

            return new AnalyzerExistingClaim(
                claim.Id,
                sectionId,
                claim.Text);
        }).ToArray();
    }

    public string GetAddedText(Change change)
    {
        if (change.PrevSnapshot is null)
        {
            throw new InvalidOperationException(
                "Updated Change has no previous Snapshot.");
        }

        var previous = change.PrevSnapshot.CleanText;
        var current = change.NewSnapshot!.CleanText;

        var result = significanceJudge.Evaluate(previous, current);

        return string.Join("\n\n", result.AddedFragments);
    }

}
