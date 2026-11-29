using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;

namespace GesDelta.Tests.Fakes;

public sealed class FakeLlmClient : ILlmClient
{
    private readonly Queue<LlmResult> _responses;
    private readonly List<LlmRequest> _requests = [];

    public FakeLlmClient(params LlmResult[] responses)
    {
        _responses = new Queue<LlmResult>(responses);
    }

    public IReadOnlyList<LlmRequest> Requests =>
        _requests.AsReadOnly();

    public int CallCount => _requests.Count;

    public int RemainingResponses => _responses.Count;

    public Task<LlmResult> CompleteAsync(
        LlmRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        _requests.Add(request);

        if (!_responses.TryDequeue(out var response))
        {
            throw new InvalidOperationException(
                "FakeLlmClient has no configured responses remaining.");
        }

        return Task.FromResult(response);
    }
}