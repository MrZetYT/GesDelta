namespace GesDelta.Core.Interfaces;

public interface IClaimIdAllocator
{
    Task<long> ReserveAsync(CancellationToken ct);
}