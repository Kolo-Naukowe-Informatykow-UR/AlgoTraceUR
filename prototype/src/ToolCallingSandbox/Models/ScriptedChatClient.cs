using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Models;

// offline stand-in for a model: plays a slow algorithm through tool calls, one call per response,
// with optional scenarios that exercise the error paths of the loop
public sealed class ScriptedChatClient(TaskInstance instance, IReadOnlyList<string> scenarios) : IChatClient
{
    public const string ModelName = "scripted";

    public static IReadOnlyList<string> KnownScenarios { get; } =
        ["invalid-first", "binding-error", "unknown-tool", "multi-call", "after-final", "never-finish", "text-answer"];

    private readonly ScriptState _state = new();
    private IEnumerator<ScriptedCall>? _algorithm;
    private ScriptedCall? _pending;
    private bool _lastCallFromAlgorithm;
    private bool _multiCallSent;
    private int _responses;
    private int _callCounter;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var history = messages as IList<ChatMessage> ?? [.. messages];
        var last = history.SelectMany(message => message.Contents).OfType<FunctionResultContent>().LastOrDefault();

        // the loop sends no tools after its iteration limit; answer with text like a model would
        var reply = options?.Tools is { Count: > 0 } ? Next(last) : Text("stopping: no tools available");
        _responses++;

        var inputChars = history.Sum(message =>
            message.Text.Length + message.Contents.OfType<FunctionResultContent>().Sum(result => result.Result?.ToString()?.Length ?? 0));
        var hasCalls = reply.Contents.OfType<FunctionCallContent>().Any();
        var response = new ChatResponse(reply)
        {
            ModelId = ModelName,
            FinishReason = hasCalls ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
            // rough estimate of 4 characters per token, only to exercise the token sums
            Usage = new UsageDetails
            {
                InputTokenCount = 50 + inputChars / 4,
                OutputTokenCount = 12,
                TotalTokenCount = 62 + inputChars / 4,
            },
        };
        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private bool Has(string scenario) => scenarios.Contains(scenario);

    private ChatMessage Next(FunctionResultContent? last)
    {
        var first = _responses == 0;
        if (Has("text-answer"))
        {
            return Text("The task is done.");
        }

        if (Has("never-finish"))
        {
            return Reply([ScriptedAlgorithms.Idle(instance, _responses)], fromAlgorithm: false);
        }

        if (first && Has("invalid-first"))
        {
            return Reply([ScriptedAlgorithms.OutOfRange(instance)], fromAlgorithm: false);
        }

        if (first && Has("binding-error"))
        {
            return Reply([ScriptedAlgorithms.WrongType(instance)], fromAlgorithm: false);
        }

        if (first && Has("unknown-tool"))
        {
            return Reply([ScriptedAlgorithms.Call("peek", ("index", 0))], fromAlgorithm: false);
        }

        if (NextAlgorithmCall(last) is not { } call)
        {
            return Text("The task is done.");
        }

        if (!_multiCallSent && Has("multi-call"))
        {
            _multiCallSent = true;
            // a probe and the first algorithm call in one response; hanoi has no probe, but its moves do not read results
            var other = ScriptedAlgorithms.Probe(instance);
            return other is not null
                ? Reply([other, call], fromAlgorithm: true)
                : Reply(NextAlgorithmCall(null) is { } second ? [call, second] : [call], fromAlgorithm: true);
        }

        if (Has("after-final") && call.Name == ScriptedAlgorithms.FinalTool(instance))
        {
            return Reply([call, ScriptedAlgorithms.Idle(instance, 0)], fromAlgorithm: false);
        }

        return Reply([call], fromAlgorithm: true);
    }

    // after an error the same call is sent again, so the algorithm recovers instead of reading a bad result
    private ScriptedCall? NextAlgorithmCall(FunctionResultContent? last)
    {
        if (_pending is not null && _lastCallFromAlgorithm && IsError(last))
        {
            return _pending;
        }

        _state.LastResult = last?.Result?.ToString();
        _algorithm ??= ScriptedAlgorithms.For(instance, _state).GetEnumerator();
        _pending = _algorithm.MoveNext() ? _algorithm.Current : null;
        return _pending;
    }

    private static bool IsError(FunctionResultContent? result) =>
        result is not null &&
        (result.Exception is not null ||
         result.Result?.ToString() is { } text &&
         (text.StartsWith("error:", StringComparison.Ordinal) || text.StartsWith("Error:", StringComparison.Ordinal)));

    private ChatMessage Reply(IEnumerable<ScriptedCall> calls, bool fromAlgorithm)
    {
        _lastCallFromAlgorithm = fromAlgorithm;
        return new ChatMessage(
            ChatRole.Assistant,
            [.. calls.Select(call => (AIContent)new FunctionCallContent($"call_{++_callCounter}", call.Name, call.Arguments))]);
    }

    private ChatMessage Text(string text)
    {
        _lastCallFromAlgorithm = false;
        return new ChatMessage(ChatRole.Assistant, text);
    }
}
