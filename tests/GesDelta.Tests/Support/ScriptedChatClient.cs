using Microsoft.Extensions.AI;

namespace GesDelta.Tests.Fakes;

public sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<
        Func<CancellationToken, Task<ChatResponse>>> _steps;

    public List<ChatMessage[]> Requests { get; } = [];

    public List<ChatOptions?> Options { get; } = [];

    public int CallCount => Requests.Count;

    public bool IsDisposed { get; private set; }

    public ScriptedChatClient(
        params Func<CancellationToken, Task<ChatResponse>>[]
            steps)
    {
        _steps = new Queue<
            Func<CancellationToken, Task<ChatResponse>>>(
            steps);
    }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Requests.Add(messages.ToArray());
        Options.Add(options);

        if (!_steps.TryDequeue(out var step))
        {
            throw new InvalidOperationException(
                "No scripted chat responses remaining.");
        }

        return step(cancellationToken);
    }

    public IAsyncEnumerable<ChatResponseUpdate>
        GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException(
            "Streaming is not used by GesDelta.");
    }

    public object? GetService(
        Type serviceType,
        object? serviceKey = null)
    {
        if (serviceKey is null &&
            serviceType.IsInstanceOfType(this))
        {
            return this;
        }

        return null;
    }

    public void Dispose()
    {
        IsDisposed = true;
    }
}