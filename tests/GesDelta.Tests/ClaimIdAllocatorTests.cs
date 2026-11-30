using GesDelta.Storage;
using GesDelta.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

[TestFixture]
public class ClaimIdAllocatorTests : DbTestBase
{
    [Test]
    public async Task Reserve_ReturnsUniqueIncreasingIds()
    {
        await using var db = NewDb();

        var allocator = new PostgresClaimIdAllocator(db);

        var first = await allocator.ReserveAsync(
            CancellationToken.None);

        var second = await allocator.ReserveAsync(
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Positive);
            Assert.That(second, Is.GreaterThan(first));
        });
    }

    [Test]
    public async Task Reserve_DoesNotInsertClaim()
    {
        await using var db = NewDb();

        var countBefore = await db.Claims.CountAsync();

        await new PostgresClaimIdAllocator(db)
            .ReserveAsync(CancellationToken.None);

        var countAfter = await db.Claims.CountAsync();

        Assert.That(countAfter, Is.EqualTo(countBefore));
    }

    [Test]
    public async Task Reserve_Rollback_DoesNotReturnId()
    {
        await using var db = NewDb();

        var allocator = new PostgresClaimIdAllocator(db);

        long reserved;

        await using (var transaction =
                     await db.Database.BeginTransactionAsync())
        {
            reserved = await allocator.ReserveAsync(
                CancellationToken.None);

            await transaction.RollbackAsync();
        }

        var next = await allocator.ReserveAsync(
            CancellationToken.None);

        Assert.That(next, Is.GreaterThan(reserved));
    }

    [Test]
    public async Task Reserve_DifferentConnections_ReturnUniqueIds()
    {
        await using var firstDb = NewDb();
        await using var secondDb = NewDb();

        var ids = await Task.WhenAll(
            new PostgresClaimIdAllocator(firstDb)
                .ReserveAsync(CancellationToken.None),

            new PostgresClaimIdAllocator(secondDb)
                .ReserveAsync(CancellationToken.None));

        Assert.That(ids.Distinct().Count(), Is.EqualTo(2));
    }
}