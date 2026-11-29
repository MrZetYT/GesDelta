using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface ILlmClient
{
    Task<LlmResult> CompleteAsync(
        LlmRequest request,
        CancellationToken ct);
}
