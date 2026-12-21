using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Agent;

namespace ToolCallingSandbox.Models;

// one http attempt of a logical request
public sealed record AttemptRecord(int Number, string Outcome, double DurationMs, double WaitBeforeMs, string? Error);

// one logical request to the model, with all its attempts
public sealed record ModelRequestRecord(
    int Index,
    int MessagesSent,
    int ToolsOffered,
    string? ToolMode,
    int ToolCallsReturned,
    long? InputTokens,
    long? OutputTokens,
    long? ReasoningTokens,
    long? CachedInputTokens,
    double LatencyMs,
    string? FinishReason,
    string? ModelId,
    double PacingWaitMs,
    IReadOnlyList<AttemptRecord> Attempts);

// a function call as the model returned it, before the loop runs it
public sealed record ReturnedCall(int Round, int Position, string CallId, string Name, string Arguments, FunctionCallContent Content);

// spaces the request starts of one process at least the given interval apart
public sealed class Pacer
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _lastStart;

    public async Task<TimeSpan> WaitTurnAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        if (interval <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var wait = _lastStart == 0 ? TimeSpan.Zero : interval - Stopwatch.GetElapsedTime(_lastStart);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            _lastStart = Stopwatch.GetTimestamp();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        finally
        {
            _gate.Release();
        }
    }
}

// sits right above the provider client: pacing, own retries, attempt timeout and a record of every request
public sealed class MeteringChatClient(
    IChatClient innerClient,
    ModelSpec spec,
    RunClock clock,
    Pacer pacer,
    IRunObserver? observer = null)
    : DelegatingChatClient(innerClient)
{
    private readonly List<ModelRequestRecord> _requests = [];
    private readonly List<ReturnedCall> _returnedCalls = [];
    private readonly Random _jitter = new();

    public IReadOnlyList<ModelRequestRecord> Requests => _requests;

    public IReadOnlyList<ReturnedCall> ReturnedCalls => _returnedCalls;

    // waits between attempts; tests replace it to run without sleeping
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        clock.ThrowIfExceeded();
        var sent = messages as IList<ChatMessage> ?? [.. messages];
        var attempts = new List<AttemptRecord>();
        var pacingWait = TimeSpan.Zero;
        var waitBefore = TimeSpan.Zero;

        for (var number = 1; ; number++)
        {
            pacingWait += await pacer.WaitTurnAsync(TimeSpan.FromMilliseconds(spec.MinRequestIntervalMs), cancellationToken);
            using var attemptSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptSource.CancelAfter(spec.AttemptTimeoutMs);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                var response = await base.GetResponseAsync(sent, options, attemptSource.Token);
                stopwatch.Stop();
                clock.Add(stopwatch.Elapsed);
                attempts.Add(new AttemptRecord(number, "ok", Ms(stopwatch.Elapsed), Ms(waitBefore), null));
                Record(sent, options, response, stopwatch.Elapsed, pacingWait, attempts);
                return response;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                clock.Add(stopwatch.Elapsed);
                var failure = RetryPolicy.Classify(exception);
                var error = Secrets.Redact(failure.Message);
                attempts.Add(new AttemptRecord(number, failure.Outcome, Ms(stopwatch.Elapsed), Ms(waitBefore), error));

                if (failure.DailyQuota)
                {
                    Record(sent, options, null, TimeSpan.Zero, pacingWait, attempts);
                    throw new QuotaExhaustedException(failure.QuotaId ?? "unknown", error);
                }

                if (!failure.Retryable || number >= spec.MaxAttempts)
                {
                    Record(sent, options, null, TimeSpan.Zero, pacingWait, attempts);
                    throw new ProviderException($"{failure.Outcome} after {number} attempt(s): {error}");
                }

                waitBefore = RetryPolicy.Backoff(number, failure.RetryDelay, _jitter);
                observer?.OnRetry(attempts[^1], waitBefore);
                await Delay(waitBefore, cancellationToken);
                if (clock.IsExceeded)
                {
                    Record(sent, options, null, TimeSpan.Zero, pacingWait, attempts);
                    clock.ThrowIfExceeded();
                }
            }
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // runs use the non streaming path; this keeps the same metering if streaming is ever used
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    private void Record(
        IList<ChatMessage> sent,
        ChatOptions? options,
        ChatResponse? response,
        TimeSpan latency,
        TimeSpan pacingWait,
        List<AttemptRecord> attempts)
    {
        var round = _requests.Count;
        var calls = response?.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToList() ?? [];
        for (var position = 0; position < calls.Count; position++)
        {
            var call = calls[position];
            _returnedCalls.Add(new ReturnedCall(round, position, call.CallId, call.Name, JsonSerializer.Serialize(call.Arguments), call));
        }

        var usage = response?.Usage;
        var request = new ModelRequestRecord(
            Index: round + 1,
            MessagesSent: sent.Count,
            ToolsOffered: options?.Tools?.Count ?? 0,
            ToolMode: options?.ToolMode?.ToString(),
            ToolCallsReturned: calls.Count,
            InputTokens: usage?.InputTokenCount,
            OutputTokens: usage?.OutputTokenCount,
            ReasoningTokens: usage?.ReasoningTokenCount,
            CachedInputTokens: usage?.CachedInputTokenCount,
            LatencyMs: Ms(latency),
            FinishReason: response?.FinishReason?.Value,
            ModelId: response?.ModelId,
            PacingWaitMs: Ms(pacingWait),
            Attempts: [.. attempts]);
        _requests.Add(request);
        observer?.OnRequest(request);
    }

    private static double Ms(TimeSpan span) => Math.Round(span.TotalMilliseconds, 1);
}
