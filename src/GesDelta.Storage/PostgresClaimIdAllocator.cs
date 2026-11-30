using GesDelta.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Storage;

public sealed class PostgresClaimIdAllocator(
    GesDeltaDbContext db) : IClaimIdAllocator
{
    public async Task<long> ReserveAsync(CancellationToken ct)
    {
        return await db.Database
            .SqlQuery<long>(
                $"SELECT nextval('claims_id_seq') AS \"Value\"")
            .SingleAsync(ct);
    }
}