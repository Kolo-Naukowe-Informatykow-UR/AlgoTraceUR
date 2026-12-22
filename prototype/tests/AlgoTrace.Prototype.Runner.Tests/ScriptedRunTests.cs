using System.Reflection;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// the scripted model under the real loop and the real prompt texts solves every task family, also when names are
// paraphrased and when a fault rejects a call
public sealed class ScriptedRunTests
{
    public static TheoryData<string, int[]> Sorts => new()
    {
        { PromptVariants.Main, [5, 3, 4, 1, 2] },
        { PromptVariants.ParaNames, [2, 1, 3] },
        { PromptVariants.ParaOrder, [4, 3, 2, 1] },
        { PromptVariants.ParaWording, [3, 1, 2] },
        { PromptVariants.CompareSymbols, [2, 3, 1] },
        { PromptVariants.NoAnnouncement, [1, 2, 3] },
    };

    [Theory]
    [MemberData(nameof(Sorts))]
    public async Task Sorting_is_solved_in_every_prompt_variant(string variant, int[] array)
    {
        var (run, outcome) = await RunAsync(Runs.Spec(Runs.Sort(array), limits: Runs.Limits with { MaxSteps = 100 }, variant: variant));

        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(0, run.Counts["validation_errors"]!.GetValue<int>());
        Assert.Equal(variant != PromptVariants.NoAnnouncement, run.Turns[0]["text"] is not null);
    }

    [Theory]
    [InlineData(PromptVariants.Main)]
    [InlineData(PromptVariants.ParaNames)]
    [InlineData(PromptVariants.HanoiState)]
    public async Task Hanoi_is_solved(string variant)
    {
        var (run, outcome) = await RunAsync(Runs.Spec(Runs.Hanoi(3), variant: variant));

        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(8, outcome.Steps);
        Assert.Equal(0, run.Counts["validation_errors"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(40, 3)]
    [InlineData(10, 0)]
    [InlineData(35, -1)]
    public async Task Search_is_solved(int target, int answer)
    {
        var (_, outcome) = await RunAsync(Runs.Spec(Runs.Search([10, 20, 30, 40, 50, 60, 70], target, answer), variant: PromptVariants.ParaNames));

        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
    }

    [Fact]
    public async Task A_rejected_call_is_sent_again()
    {
        var faults = new FaultPlan(FaultPlan.OneOff, 1, "Error: the tool is temporarily unavailable. The call was not executed.", 7, 2);

        var (run, outcome) = await RunAsync(Runs.Spec(Runs.Sort(3, 1, 2), limits: Runs.Limits with { MaxSteps = 100 }, faults: faults));

        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(1, run.Counts["injected_faults"]!.GetValue<int>());
    }

    // the adapter keys are the environment keys: one contract, written down twice
    [Fact]
    public void Adapter_keys_and_error_kinds_equal_the_environment_ones()
    {
        Assert.Equal(Constants(typeof(ChatKeys)), Constants(typeof(AdapterKeys)));
        Assert.Equal(Constants(typeof(ErrorKinds)), Constants(typeof(AdapterErrorKinds)));
    }

    static async Task<(RecordedRun Run, RunOutcome Outcome)> RunAsync(RunSpec spec)
    {
        using var model = new ScriptedChatClient(Models.Ollama(), AdapterRetryOptions.Protocol, new AdapterRunContext(spec.Header.RunId, null, null));
        var run = new RecordedRun();
        var outcome = await new RunLoop(new FakeClock(Runs.Start))
            .RunAsync(spec, model, run, NoCostGuard.Instance, TestContext.Current.CancellationToken);
        return (run, outcome);
    }

    static Dictionary<string, string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);
}
