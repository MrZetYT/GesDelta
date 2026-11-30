using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Storage;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class DescriptionReader(
    GesDeltaDbContext db,
    DescriptionFileStore files,
    ILogger<DescriptionReader>? logger = null)
{
    public async Task<DescriptionReadResult> ReadAsync(
        long topicId,
        CancellationToken ct)
    {
        var topic = await db.Topics
                        .AsNoTracking()
                        .SingleOrDefaultAsync(t => t.Id == topicId, ct)
                    ?? throw new ArgumentException(
                        $"Topic {topicId} not found.");

        var document = await db.Documents
                           .AsNoTracking()
                           .SingleOrDefaultAsync(
                               d => d.TopicId == topicId &&
                                    d.Kind == DocumentKind.Description,
                               ct)
                       ?? throw new InvalidOperationException(
                           $"Description document is missing for topic {topicId}. " +
                           "Check monitoring initialization.");

        var version = await db.DocumentVersions
            .AsNoTracking()
            .Where(v => v.DocumentId == document.Id)
            .OrderByDescending(v => v.VersionNo)
            .FirstOrDefaultAsync(ct);

        if (version is null)
        {
            return new DescriptionReadResult(
                DescriptionDocument.Empty(topic.Name),
                null);
        }

        var description = await files.ReadAsync(
            version.FilePath,
            version.FileHash,
            ct,
            logger);

        if (description.Topic != topic.Name)
        {
            throw new InvalidOperationException(
                "Description belongs to another topic.");
        }

        return new DescriptionReadResult(
            description, version);
    }
}

public sealed record DescriptionReadResult(
    DescriptionDocument Document,
    DocumentVersion? Version)
{
    public int VersionNo => Version?.VersionNo ?? 0;
}