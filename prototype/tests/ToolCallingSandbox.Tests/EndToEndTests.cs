using Google.GenAI;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

// scripted model through the real agent loop and middleware
public sealed class EndToEndTests
{
    private const int PlanSeed = 20261123;

    // short call timeout and fault delay keep the fault tests fast
    private static readonly RunLimits FastLimits = new(CallTimeoutMs: 100, FaultDelayMs: 400);

    [Theory]
    [InlineData(TaskFamilies.Sort, 5, EndReasons.Finished)]
    [InlineData(TaskFamilies.Sort, 10, EndReasons.Finished)]
    [InlineData(TaskFamilies.Search, 31, EndReasons.Answered)]
    [InlineData(TaskFamilies.Hanoi, 4, EndReasons.Finished)]
    public async Task ScriptedRunSucceeds(string family, int size, string endReason)
    {
        var record = await Run(family, size);

        Assert.True(record.Success, record.Summary());
        Assert.Equal(endReason, record.EndReason);
        Assert.Equal(0, record.ErrorEvents);
        Assert.Equal(record.Calls, record.CallLog.Count);
        Assert.True(record.Calls <= record.CallBudget);
        // the final tool ends the loop without one more request for a closing text
        Assert.Equal(record.Calls, record.Requests);
        Assert.All(record.CallLog, call => Assert.Equal(CallOutcomes.Ok, call.Outcome));
        Assert.Equal(ScriptedChatClient.ModelName, record.ReportedModelVersion);
        Assert.All(record.RequestLog, request => Assert.Equal("ok", Assert.Single(request.Attempts).Outcome));
    }

    [Fact]
    public async Task CallBudgetStopsARunThatNeverFinishes()
    {
        var record = await Run(TaskFamilies.Sort, 5, scenarios: "never-finish");

        Assert.Equal(EndReasons.CallBudget, record.EndReason);
        Assert.False(record.Success);
        Assert.Equal(record.CallBudget, record.Calls);
        Assert.Equal(record.CallBudget, record.Requests);
    }

    [Fact]
    public async Task RoundLimitEndsALoopOfUnknownCalls()
    {
        var instance = Instance(TaskFamilies.Hanoi, 3);
        var record = await Run(TaskFamilies.Hanoi, 3, clientFactory: (_, _) => new UnknownCallsClient());

        Assert.Equal(EndReasons.RoundLimit, record.EndReason);
        // budget + 1 rounds with tools, then one request without tools
        Assert.Equal(instance.CallBudget + 2, record.Requests);
        Assert.Equal(0, record.RequestLog[^1].ToolsOffered);
        Assert.All(record.CallLog, call => Assert.Equal(CallOutcomes.UnknownFunction, call.Outcome));
    }

    [Fact]
    public async Task TextWithoutTheFinalToolIsATextAnswer()
    {
        var record = await Run(TaskFamilies.Sort, 5, scenarios: "text-answer");

        Assert.Equal(EndReasons.TextAnswer, record.EndReason);
        Assert.False(record.Success);
        Assert.Equal(1, record.Requests);
        Assert.Equal(0, record.Calls);
        Assert.Equal("The task is done.", record.FinalText);
    }

    [Fact]
    public async Task ValidationErrorIsCountedAndRecovered()
    {
        var record = await Run(TaskFamilies.Search, 31, scenarios: "invalid-first");

        Assert.True(record.Success, record.Summary());
        Assert.Equal(1, record.ValidationErrors);
        Assert.Equal(1, record.ValidationErrorsByCategory["index_out_of_range"]);
        Assert.Equal(1, record.ErrorEvents);
        Assert.Equal(1, record.RecoveredErrors);
        Assert.False(record.CallLog[0].StateChanged);
    }

    [Fact]
    public async Task BindingErrorReachesTheMiddlewareAndTheModel()
    {
        var capture = new List<FunctionResultContent>();
        var record = await Run(TaskFamilies.Sort, 5, scenarios: "binding-error", capture: capture);

        Assert.True(record.Success, record.Summary());
        Assert.Equal(1, record.BindingErrors);
        Assert.Equal(CallOutcomes.BindingError, record.CallLog[0].Outcome);
        Assert.Equal(1, record.RecoveredErrors);
        // the model gets an error text and the exception travels with the result
        var first = capture[0];
        Assert.NotNull(first.Exception);
        Assert.StartsWith("Error:", first.Result?.ToString());
    }

    [Fact]
    public async Task UnknownFunctionNeverReachesTheMiddleware()
    {
        var capture = new List<FunctionResultContent>();
        var record = await Run(TaskFamilies.Search, 7, scenarios: "unknown-tool", capture: capture);

        Assert.True(record.Success, record.Summary());
        Assert.Equal(1, record.UnknownFunctions);
        Assert.Equal("peek", record.CallLog[0].Name);
        Assert.Contains("not found", capture[0].Result?.ToString());
        Assert.Null(capture[0].Exception);
    }

    [Fact]
    public async Task SeveralCallsInOneResponseAreAllExecuted()
    {
        var record = await Run(TaskFamilies.Sort, 5, scenarios: "multi-call");

        Assert.True(record.Success, record.Summary());
        Assert.Equal(record.Requests + 1, record.Calls);
        Assert.Equal(2, record.RequestLog[0].ToolCallsReturned);
        Assert.Equal([0, 1], record.CallLog.Where(call => call.Round == 0).Select(call => call.Position));
        Assert.All(record.CallLog, call => Assert.Equal(CallOutcomes.Ok, call.Outcome));
    }

    [Fact]
    public async Task CallAfterTheFinalToolInTheSameResponseIsNotExecuted()
    {
        var record = await Run(TaskFamilies.Hanoi, 3, scenarios: "after-final");

        Assert.True(record.Success, record.Summary());
        Assert.Equal(EndReasons.Finished, record.EndReason);
        var last = record.CallLog[^1];
        Assert.Equal("move", last.Name);
        Assert.Equal(CallOutcomes.NotExecuted, last.Outcome);
        Assert.Equal(1, record.NotExecuted);
    }

    [Fact]
    public async Task InjectedFaultsAndTimeoutsAreRecovered()
    {
        // fixed by the run id; at 0.3 this instance happens to draw six faults in a row
        var record = await Run(TaskFamilies.Sort, 10, faultRate: 0.2, limits: FastLimits);

        Assert.True(record.Success, record.Summary());
        Assert.True(record.InjectedFaults > 0, record.Summary());
        Assert.True(record.InjectedTimeouts > 0, record.Summary());
        Assert.True(record.RecoveredErrors > 0);
        Assert.Equal(record.InjectedFaults + record.InjectedTimeouts, record.ErrorEvents);
        Assert.All(record.CallLog.Where(call => call.Outcome == CallOutcomes.InjectedTimeout),
            call => Assert.StartsWith("TimeoutException", call.Result));
    }

    [Fact]
    public async Task FaultsInARowEndTheRunWithConsecutiveErrors()
    {
        var record = await Run(TaskFamilies.Search, 31, faultRate: 1.0, limits: FastLimits);

        Assert.Equal(EndReasons.ConsecutiveErrors, record.EndReason);
        Assert.False(record.Success);
        Assert.Equal(FastLimits.MaxConsecutiveErrors + 1, record.Calls);
        Assert.NotNull(record.Error);
    }

    [Fact]
    public async Task SameRunIdGivesTheSameFaults()
    {
        var first = await Run(TaskFamilies.Hanoi, 4, faultRate: 0.3, limits: FastLimits);
        var second = await Run(TaskFamilies.Hanoi, 4, faultRate: 0.3, limits: FastLimits);

        Assert.Equal(first.CallLog.Select(call => call.Outcome), second.CallLog.Select(call => call.Outcome));
    }

    [Fact]
    public async Task ActiveTimeLimitEndsTheRun()
    {
        var record = await Run(TaskFamilies.Sort, 5, limits: new RunLimits(ActiveRunMinutes: 0));

        Assert.Equal(EndReasons.RunTimeout, record.EndReason);
        Assert.Equal(1, record.Requests);
    }

    [Fact]
    public async Task ProviderErrorEndsTheRunWithItsAttempts()
    {
        var record = await Run(TaskFamilies.Sort, 5, clientFactory: (_, _) => new FailingClient(
            new ClientError("model not found", 404, "NOT_FOUND", new InvalidOperationException("inner"))));

        Assert.Equal(EndReasons.ProviderError, record.EndReason);
        Assert.StartsWith("404", record.Error);
        Assert.Equal("404", Assert.Single(record.RequestLog[0].Attempts).Outcome);
    }

    internal static TaskInstance Instance(string family, int size) => InstanceGenerator.Create(PlanSeed, family, size, 1);

    internal static Task<RunRecord> Run(
        string family,
        int size,
        double faultRate = 0,
        RunLimits? limits = null,
        Func<ModelSpec, TaskInstance, IChatClient>? clientFactory = null,
        List<FunctionResultContent>? capture = null,
        params string[] scenarios)
    {
        var instance = Instance(family, size);
        var model = new ModelSpec("scripted", Providers.Scripted, "scripted", Scenarios: scenarios);
        var spec = new RunSpec($"test-scripted-{family}-{size}-r01-f{faultRate * 100:00}", "test", model.Key, model.ModelId,
            family, size, 1, faultRate, instance.InstanceId);
        clientFactory ??= capture is null
            ? null
            : (modelSpec, task) => new CapturingClient(new ScriptedChatClient(task, modelSpec.Scenarios ?? []), capture);
        return AgentRunner.RunAsync(spec, instance, model, limits ?? new RunLimits(), new Pacer(), TestContext.Current.CancellationToken, clientFactory);
    }

    // keeps every function result the model gets, in order
    private sealed class CapturingClient(IChatClient inner, List<FunctionResultContent> capture) : DelegatingChatClient(inner)
    {
        private int _seen;

        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var history = messages.ToList();
            var results = history.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToList();
            capture.AddRange(results.Skip(_seen));
            _seen = results.Count;
            return base.GetResponseAsync(history, options, cancellationToken);
        }
    }

    // calls a tool that does not exist while tools are offered
    private sealed class UnknownCallsClient : IChatClient
    {
        private int _calls;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ChatMessage reply = options?.Tools is { Count: > 0 }
                ? new(ChatRole.Assistant, [new FunctionCallContent($"call_{++_calls}", "peek", new Dictionary<string, object?> { ["index"] = 0 })])
                : new(ChatRole.Assistant, "no tools left");
            return Task.FromResult(new ChatResponse(reply) { ModelId = "unknown-calls" });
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

    internal sealed class FailingClient(Exception exception) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => Task.FromException<ChatResponse>(exception);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
