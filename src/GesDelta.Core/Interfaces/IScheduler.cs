namespace GesDelta.Core.Interfaces;

public interface IScheduler
{
    Task<IReadOnlyList<long>> GetDueTopicsAsync(CancellationToken ct);
}
