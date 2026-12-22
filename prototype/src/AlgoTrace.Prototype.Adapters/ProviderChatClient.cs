using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Adapters;

// base of every adapter: one IChatClient per run with our own retry loop, the raw file and the algotrace.* keys
// of the contract; a subclass only builds the request of its api, sends one attempt and maps a 2xx answer
public abstract class ProviderChatClient : IChatClient
{
    // one connection pool per process; a run gets its own recording handler on top
    static readonly HttpMessageHandler SharedHandler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    readonly AdapterRetryOptions _retry;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    readonly Func<double> _jitter;
    readonly TimeProvider _time;
    readonly Lazy<RawLog?> _raw;
    int _requests;

    protected ProviderChatClient(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks)
    {
        Model = model;
        Run = run;
        Hooks = hooks ?? new AdapterHooks();
        _retry = retry;
        _delay = Hooks.Delay ?? ((wait, ct) => Task.Delay(wait, ct));
        _jitter = Hooks.Jitter ?? Random.Shared.NextDouble;
        _time = Hooks.Time ?? TimeProvider.System;
        Recorder = new RecordingHandler(Hooks.InnerHandler ?? SharedHandler);
        Http = new HttpClient(Recorder, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _raw = new Lazy<RawLog?>(() => run.RawLogPath is null ? null : new RawLog(run.RawLogPath, Secret));
    }

    public ModelEntry Model { get; }

    // parameters exactly as sent, in the names of the provider, without tools, messages and secrets
    public abstract JsonObject SettingsSent { get; }

    // strict went out with the tools (only where the api has it)
    public abstract bool StrictToolsSent { get; }

    protected AdapterRunContext Run { get; }

    protected AdapterHooks Hooks { get; }

    protected RecordingHandler Recorder { get; }

    protected HttpClient Http { get; }

    // the key value, masked in the raw file
    protected virtual string? Secret => null;

    public virtual Task<LocalServerInfo?> ProbeAsync(CancellationToken cancellationToken) =>
        Task.FromResult<LocalServerInfo?>(null);

    // one attempt: builds the request of the api, sends it and maps a 2xx answer; any other answer throws
    protected abstract Task<ChatResponse> SendAttemptAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, int requestNumber, CancellationToken cancellationToken);

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var n = ++_requests;
        var history = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        var ts = _time.GetUtcNow();
        var attempts = new List<RawAttempt>();
        var retries = new JsonArray();
        var maxAttempts = _retry.MaxApiRetries + 1;
        Recorder.BeginRequest();
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Recorder.BeginAttempt();
            var started = Stopwatch.GetTimestamp();
            FailedAttempt failure;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(Model.Timeouts.RequestTimeoutS));
                try
                {
                    var response = await SendAttemptAsync(history, options, n, timeout.Token);
                    var latency = Recorder.Last?.DurationMs ?? Elapsed(started);
                    attempts.Add(Attempt(latency, 0));
                    var rawRef = WriteRaw(n, ts, attempts);
                    return Complete(response, attempt, retries, latency, rawRef);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e) when (e is OperationCanceledException or TimeoutException)
                {
                    failure = RetryRules.Timeout();
                }
                catch (Exception) when (Recorder.Last is { Status: { } status } last && status is < 200 or >= 300)
                {
                    failure = RetryRules.Classify(status, last.Body, last.Headers, _time.GetUtcNow());
                }
                catch (HttpRequestException) when (Recorder.Last is null)
                {
                    failure = RetryRules.Network();
                }
                catch (IOException) when (Recorder.Last is null)
                {
                    failure = RetryRules.Network();
                }
            }

            var final = attempt >= maxAttempts || failure.Kind != FailureKind.Retry;
            var wait = final ? TimeSpan.Zero : RetryRules.Wait(attempt, failure.RetryAfter, _retry, _jitter());
            var waitMs = (long)wait.TotalMilliseconds;
            retries.Add(new JsonObject
            {
                ["status"] = failure.Status,
                ["error_type"] = failure.ErrorType,
                ["wait_ms"] = waitMs,
            });
            attempts.Add(Attempt(Recorder.Last?.DurationMs ?? Elapsed(started), waitMs));
            if (final)
            {
                var rawRef = WriteRaw(n, ts, attempts);
                return Failure(failure, n, attempt, retries, rawRef);
            }

            await _delay(wait, cancellationToken);
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("the protocol sends no streaming requests");

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            Http.Dispose();
        }
    }

    // the key from the variable named in api_key_env; never from a file
    protected string RequireKey()
    {
        var variable = Model.Api.ApiKeyEnv
            ?? throw new InvalidOperationException($"model {Model.ModelKey} names no api_key_env");
        var value = (Hooks.GetEnv ?? Environment.GetEnvironmentVariable)(variable);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"environment variable {variable} with the API key of model {Model.ModelKey} is not set")
            : value.Trim();
    }

    // call_<n>_<index> when the answer carries no id
    protected static string CallId(string? id, int requestNumber, int index) =>
        string.IsNullOrEmpty(id) ? $"call_{requestNumber}_{index}" : id;

    // the text of a tool result as the environment sent it
    protected static string ResultText(FunctionResultContent result) => result.Result switch
    {
        null => "",
        string text => text,
        _ => result.Result.ToString() ?? "",
    };

    // name of the tool behind each call id of the history, for apis that answer by name
    protected static Dictionary<string, string> CallNames(IEnumerable<ChatMessage> messages) =>
        messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .GroupBy(c => c.CallId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Name, StringComparer.Ordinal);

    static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    RawAttempt Attempt(long durationMs, long waitMs)
    {
        var last = Recorder.Last;
        return new RawAttempt(last?.Status, last?.Headers ?? new Dictionary<string, string>(), last?.Body, durationMs, waitMs);
    }

    // a raw line only for a request that went over http
    string? WriteRaw(int n, DateTimeOffset ts, List<RawAttempt> attempts)
    {
        if (_raw.Value is not { } raw || Recorder.Request is not { } request)
        {
            return null;
        }

        raw.Append(n, ts, request, attempts);
        return $"{Run.RunId}.raw.jsonl#{n}";
    }

    static ChatResponse Complete(ChatResponse response, int attempts, JsonArray retries, long latencyMs, string? rawRef)
    {
        var extra = response.AdditionalProperties ??= [];
        extra[AdapterKeys.LatencyMs] = latencyMs;
        extra[AdapterKeys.Attempts] = attempts;
        extra[AdapterKeys.Retries] = retries;
        extra[AdapterKeys.RawRef] = rawRef;
        return response;
    }

    // no exception after the attempts are used up: the attempts would be lost (adapters.md section 4.1)
    static ChatResponse Failure(FailedAttempt failure, int n, int attempts, JsonArray retries, string? rawRef)
    {
        var kind = failure.Kind switch
        {
            FailureKind.DailyLimit => AdapterErrorKinds.DailyLimit,
            FailureKind.ContextExceeded => AdapterErrorKinds.ContextExceeded,
            FailureKind.ProviderFunds => AdapterErrorKinds.ProviderFunds,
            _ => AdapterErrorKinds.ApiError,
        };
        var cause = failure.Status is { } status ? $"HTTP {status}" : failure.ErrorType;
        var noun = attempts == 1 ? "attempt" : "attempts";
        return new ChatResponse
        {
            FinishReason = new ChatFinishReason("error"),
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [AdapterKeys.ErrorKind] = kind,
                [AdapterKeys.ErrorType] = failure.ErrorType,
                [AdapterKeys.ErrorMessage] = $"{attempts} {noun} of the request for turn {n} failed with {cause}",
                [AdapterKeys.Attempts] = attempts,
                [AdapterKeys.Retries] = retries,
                [AdapterKeys.RawRef] = rawRef,
            },
        };
    }
}
