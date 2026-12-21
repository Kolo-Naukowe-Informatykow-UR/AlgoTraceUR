using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

// the live view sees the same calls and requests the run record keeps
public sealed class RunObserverTests
{
    [Theory]
    [InlineData(TaskFamilies.Sort, 5, 0)]
    [InlineData(TaskFamilies.Search, 31, 0)]
    [InlineData(TaskFamilies.Hanoi, 3, 0.3)]
    public async Task ObserverSeesEveryExecutedCallAndRequest(string family, int size, double faultRate)
    {
        var observer = new RecordingObserver();
        var record = await Run(family, size, faultRate, observer, "invalid-first");

        var executed = record.CallLog.Where(call => call.Outcome != CallOutcomes.NotExecuted).ToList();
        Assert.Equal(executed.Count, observer.Calls.Count);
        Assert.Equal(executed.Select(call => (call.Name, call.Arguments, call.Outcome, call.StateChanged)),
            observer.Calls.Select(call => (call.Name, call.Arguments, call.Outcome, call.StateChanged)));
        Assert.Equal(Enumerable.Range(1, observer.Calls.Count), observer.Calls.Select(call => call.Index));
        Assert.Equal(record.RequestLog.Select(request => request.Index), observer.Requests.Select(request => request.Index));
        Assert.Equal(record.InputTokens, observer.Requests.Sum(request => request.InputTokens ?? 0));
    }

    private static Task<RunRecord> Run(string family, int size, double faultRate, IRunObserver observer, params string[] scenarios)
    {
        var instance = EndToEndTests.Instance(family, size);
        var model = new ModelSpec("scripted", Providers.Scripted, "scripted", Scenarios: scenarios);
        var spec = new RunSpec($"test-observer-{family}-{size}", "test", model.Key, model.ModelId, family, size, 1, faultRate,
            instance.InstanceId);
        var limits = new RunLimits(CallTimeoutMs: 100, FaultDelayMs: 400);
        return AgentRunner.RunAsync(spec, instance, model, limits, new Pacer(), TestContext.Current.CancellationToken,
            observer: observer);
    }

    private sealed class RecordingObserver : IRunObserver
    {
        public List<ModelRequestRecord> Requests { get; } = [];

        public List<ToolCallRecord> Calls { get; } = [];

        public void OnRequest(ModelRequestRecord request) => Requests.Add(request);

        public void OnRetry(AttemptRecord attempt, TimeSpan wait)
        {
        }

        public void OnCall(ToolCallRecord call) => Calls.Add(call);
    }
}
