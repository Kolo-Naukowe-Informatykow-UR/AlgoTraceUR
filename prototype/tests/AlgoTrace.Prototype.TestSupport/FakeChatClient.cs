using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.TestSupport;

// a model without network: answers with the responses given in advance and keeps every request
public sealed class FakeChatClient(IEnumerable<ChatResponse> responses, Action<int>? onRequest = null) : IChatClient
{
    private readonly Queue<ChatResponse> _responses = new(responses);

    // a copy of the messages of every request, in order
    public List<List<ChatMessage>> Requests { get; } = [];

    public List<ChatOptions?> Options { get; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add([.. messages]);
        Options.Add(options);
        onRequest?.Invoke(Requests.Count);
        cancellationToken.ThrowIfCancellationRequested();
        if (_responses.Count == 0)
        {
            throw new InvalidOperationException($"request {Requests.Count}: the script has no more responses");
        }

        return Task.FromResult(_responses.Dequeue());
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("the environment does not stream");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
