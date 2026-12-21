using Google.GenAI;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;

namespace ToolCallingSandbox.Tests;

public sealed class RetryPolicyTests
{
    private const string MinuteQuota = "GenerateRequestsPerMinutePerProjectPerModel-FreeTier";
    private const string DayQuota = "GenerateRequestsPerDayPerProjectPerModel-FreeTier";

    private static readonly ModelSpec Spec = new("fake", Providers.Gemini, "fake-model", null, 0, 2000, 3);

    [Fact]
    public async Task Retries429AndWaitsAtLeastTheRetryDelay()
    {
        var (meter, inner, waits) = Create(Spec, Fail(Error429(MinuteQuota, "7s")));

        var response = await Send(meter);

        Assert.Equal("fake-001", response.ModelId);
        Assert.Equal(2, inner.Calls);
        Assert.Equal(["429", "ok"], meter.Requests[0].Attempts.Select(attempt => attempt.Outcome));
        Assert.True(waits[0] >= TimeSpan.FromSeconds(7));
        Assert.True(meter.Requests[0].Attempts[1].WaitBeforeMs >= 7000);
    }

    [Fact]
    public async Task Retries503WithExponentialBackoff()
    {
        var (meter, _, waits) = Create(Spec, Fail(new ServerError("unavailable", 503, "UNAVAILABLE", new InvalidOperationException("inner"))));

        await Send(meter);

        Assert.Equal(["5xx", "ok"], meter.Requests[0].Attempts.Select(attempt => attempt.Outcome));
        Assert.InRange(waits[0].TotalSeconds, 2, 3);
    }

    [Fact]
    public async Task RetriesAnAttemptThatTimesOut()
    {
        var spec = Spec with { AttemptTimeoutMs = 100 };
        var (meter, inner, _) = Create(spec, token => Task.Delay(Timeout.Infinite, token));

        await Send(meter);

        Assert.Equal(2, inner.Calls);
        Assert.Equal(["timeout", "ok"], meter.Requests[0].Attempts.Select(attempt => attempt.Outcome));
    }

    [Fact]
    public async Task RetriesNetworkErrors()
    {
        var (meter, _, _) = Create(Spec, Fail(new HttpRequestException("connection reset")));

        await Send(meter);

        Assert.Equal(["network", "ok"], meter.Requests[0].Attempts.Select(attempt => attempt.Outcome));
    }

    [Fact]
    public async Task DailyQuotaStopsAtOnce()
    {
        var (meter, inner, _) = Create(Spec, Fail(Error429(DayQuota, "3600s")));

        var exception = await Assert.ThrowsAsync<QuotaExhaustedException>(() => Send(meter));

        Assert.Equal(DayQuota, exception.QuotaId);
        Assert.Equal(1, inner.Calls);
        Assert.Single(meter.Requests[0].Attempts);
    }

    [Fact]
    public async Task BadRequestIsNotRetried()
    {
        var (meter, inner, _) = Create(Spec, Fail(new ClientError("bad request", 400, "INVALID_ARGUMENT", new InvalidOperationException("inner"))));

        var exception = await Assert.ThrowsAsync<ProviderException>(() => Send(meter));

        Assert.StartsWith("400", exception.Message);
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task GivesUpAfterMaxAttempts()
    {
        var failure = Fail(new ServerError("unavailable", 503, "UNAVAILABLE", new InvalidOperationException("inner")));
        var (meter, inner, _) = Create(Spec, failure, failure, failure);

        await Assert.ThrowsAsync<ProviderException>(() => Send(meter));

        Assert.Equal(3, inner.Calls);
        Assert.Equal(3, meter.Requests[0].Attempts.Count);
    }

    [Fact]
    public async Task StopsWhenTheActiveTimeIsOver()
    {
        var clock = new RunClock(TimeSpan.Zero);
        clock.Add(TimeSpan.FromMilliseconds(1));
        var inner = new FlakyClient([]);
        var meter = new MeteringChatClient(inner, Spec, clock, new Pacer());

        await Assert.ThrowsAsync<RunTimeoutException>(() => Send(meter));

        Assert.Equal(0, inner.Calls);
    }

    [Fact]
    public async Task KeyValuesNeverReachErrorsOrRecords()
    {
        const string variable = "GEMINI_API_KEY_3";
        const string fakeKey = "fake-key-value-1234567890";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, fakeKey);
        try
        {
            var (meter, _, _) = Create(Spec, Fail(new ClientError($"invalid key {fakeKey}", 400, "INVALID_ARGUMENT", new InvalidOperationException("inner"))));

            var exception = await Assert.ThrowsAsync<ProviderException>(() => Send(meter));

            Assert.DoesNotContain(fakeKey, exception.Message);
            Assert.Contains("***", exception.Message);
            Assert.DoesNotContain(fakeKey, meter.Requests[0].Attempts[0].Error);
            Assert.Equal("text *** text", Secrets.Redact($"text {fakeKey} text"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public void BackoffGrowsAndIsCapped()
    {
        var random = new Random(1);

        Assert.InRange(RetryPolicy.Backoff(1, null, random).TotalSeconds, 2, 3);
        Assert.InRange(RetryPolicy.Backoff(3, null, random).TotalSeconds, 8, 9);
        Assert.Equal(TimeSpan.FromSeconds(60), RetryPolicy.Backoff(10, null, random));
        Assert.Equal(TimeSpan.FromSeconds(30), RetryPolicy.Backoff(1, TimeSpan.FromSeconds(30), random));
    }

    [Fact]
    public void ParsesRetryDelayFromEscapedJson()
    {
        Assert.Equal(TimeSpan.FromSeconds(12.5), RetryPolicy.ParseRetryDelay("""{\"retryDelay\": \"12.5s\"}"""));
        Assert.Null(RetryPolicy.ParseRetryDelay("no delay here"));
    }

    [Fact]
    public async Task PacerSpacesRequestStarts()
    {
        var pacer = new Pacer();
        var interval = TimeSpan.FromMilliseconds(300);

        var first = await pacer.WaitTurnAsync(interval, TestContext.Current.CancellationToken);
        var second = await pacer.WaitTurnAsync(interval, TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.Zero, first);
        Assert.True(second > TimeSpan.FromMilliseconds(200));
    }

[Fact]
    public async Task ObserverSeesTheRetryAndTheRequest()
    {
        var observer = new RetryObserver();
        var inner = new FlakyClient([Fail(new ServerError("unavailable", 503, "UNAVAILABLE", new InvalidOperationException("inner")))]);
        var meter = new MeteringChatClient(inner, Spec, new RunClock(TimeSpan.FromMinutes(15)), new Pacer(), observer)
        {
            Delay = (_, _) => Task.CompletedTask,
        };

        await Send(meter);

        var (attempt, wait) = Assert.Single(observer.Retries);
        Assert.Equal("5xx", attempt.Outcome);
        Assert.True(wait > TimeSpan.Zero);
        Assert.Equal(["5xx", "ok"], Assert.Single(observer.Requests).Attempts.Select(item => item.Outcome));
    }

    private static ApiException Error429(string quotaId, string retryDelay) => new ClientError(
        $$$"""{"error": {"code": 429, "status": "RESOURCE_EXHAUSTED", "details": [{"violations": [{"quotaId": "{{{quotaId}}}"}]}, {"retryDelay": "{{{retryDelay}}}"}]}}""",
        429,
        "RESOURCE_EXHAUSTED",
        new InvalidOperationException("inner"));

    private static Func<CancellationToken, Task> Fail(Exception exception) => _ => Task.FromException(exception);

    private static (MeteringChatClient Meter, FlakyClient Inner, List<TimeSpan> Waits) Create(
        ModelSpec spec,
        params Func<CancellationToken, Task>[] failures)
    {
        var waits = new List<TimeSpan>();
        var inner = new FlakyClient(failures);
        var meter = new MeteringChatClient(inner, spec, new RunClock(TimeSpan.FromMinutes(15)), new Pacer())
        {
            Delay = (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            },
        };
        return (meter, inner, waits);
    }

    private static Task<ChatResponse> Send(MeteringChatClient meter) =>
        meter.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")], null, TestContext.Current.CancellationToken);

    // fails with the queued failures in order, then answers
    private sealed class FlakyClient(IEnumerable<Func<CancellationToken, Task>> failures) : IChatClient
    {
        private readonly Queue<Func<CancellationToken, Task>> _failures = new(failures);

        public int Calls { get; private set; }

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            if (_failures.TryDequeue(out var failure))
            {
                await failure(cancellationToken);
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")) { ModelId = "fake-001" };
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class RetryObserver : IRunObserver
    {
        public List<ModelRequestRecord> Requests { get; } = [];

        public List<(AttemptRecord Attempt, TimeSpan Wait)> Retries { get; } = [];

        public void OnRequest(ModelRequestRecord request) => Requests.Add(request);

        public void OnRetry(AttemptRecord attempt, TimeSpan wait) => Retries.Add((attempt, wait));

        public void OnCall(ToolCallRecord call)
        {
        }
    }
}