using AlgoTrace.Prototype.TestSupport;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Environment.Tests;

// one run of the loop on a scripted fake model, recorded and checked line by line
public static class RunLoops
{
    public static async Task<(RecordedRun Run, RunOutcome Outcome, FakeChatClient Client)> RunAsync(
        RunSpec spec, Script script, FakeClock? clock = null, ICostGuard? costGuard = null,
        Action<int>? onRequest = null, CancellationTokenSource? cancel = null)
    {
        var run = new RecordedRun();
        var client = script.Client(onRequest);
        var outcome = await new RunLoop(clock ?? new FakeClock(Runs.Start)).RunAsync(spec, client, run,
            costGuard ?? NoCostGuard.Instance, cancel?.Token ?? TestContext.Current.CancellationToken);
        return (run, outcome, client);
    }

    // for FsCheck properties, which are not async; the fake client answers at once
    public static (RecordedRun Run, RunOutcome Outcome) Run(RunSpec spec, IEnumerable<ChatResponse> responses)
    {
        var run = new RecordedRun();
        var outcome = new RunLoop(new FakeClock(Runs.Start))
            .RunAsync(spec, new FakeChatClient(responses), run, NoCostGuard.Instance).GetAwaiter().GetResult();
        return (run, outcome);
    }
}
