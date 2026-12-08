using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IQaTraceStore
{
    Task<string?> WriteQaAsync(QaTrace trace, CancellationToken ct);
}
