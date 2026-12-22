using AlgoTrace.Prototype.TestSupport;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Environment.Tests;

// a sorting run: a permutation and turns of calls in the short form of Script; an empty turn is text
public sealed record SortCase(int[] Array, string[][] Turns)
{
    public override string ToString() =>
        $"[{string.Join(", ", Array)}] {string.Join(" | ", Turns.Select(t => t.Length == 0 ? "text" : string.Join("; ", t)))}";

    // the turns and a final done, so that every run ends before the script does
    public List<ChatResponse> Responses()
    {
        var script = new Script();
        foreach (var turn in Turns)
        {
            if (turn.Length == 0)
            {
                script.Text("let me think");
            }
            else
            {
                script.Calls(turn);
            }
        }

        return script.Calls("done").Responses;
    }
}

public static class SortCases
{
    public static Arbitrary<SortCase> Case() =>
        Gen.Choose(2, 7)
            .SelectMany(n => Gen.Shuffle(Enumerable.Range(1, n)).SelectMany(array =>
                Gen.ArrayOf(Turn(n)).Select(turns => new SortCase(array, turns))))
            .ToArbitrary();

    static Gen<string[]> Turn(int n) => Gen.Frequency(
        (1, Gen.Constant(Array.Empty<string>())),
        (6, Gen.Choose(1, 3).SelectMany(k => Gen.ArrayOf(Call(n), k))));

    // indexes from -1 to n reach both ends of the range; a few calls are broken on purpose
    static Gen<string> Call(int n) => Gen.Frequency(
        (5, Gen.Zip(Gen.Choose(-1, n), Gen.Choose(-1, n), (i, j) => $$"""compare {"i":{{i}},"j":{{j}}}""")),
        (5, Gen.Zip(Gen.Choose(-1, n), Gen.Choose(-1, n), (i, j) => $$"""swap {"i":{{i}},"j":{{j}}}""")),
        (1, Gen.Constant("done")),
        (1, Gen.Elements("foo {}", """compare {"i":0}""", """swap {"i":1.5,"j":0}""", "compare {i:0", """swap {"i":0,"i":1}""")));
}

// environment.md section 8, T14: the same run gives the same bytes; swap keeps the values, the rest keeps the state
public sealed class RunPropertyTests
{
    static readonly RunLimits Limits = Runs.Limits with { MaxSteps = 25, MaxErrors = 6 };

    [Property(Arbitrary = [typeof(SortCases)], MaxTest = 200)]
    public void Random_calls_keep_the_values_and_change_the_state_only_by_a_swap(SortCase c)
    {
        var spec = Runs.Spec(Runs.Sort(c.Array), Limits);
        var (run, outcome) = RunLoops.Run(spec, c.Responses());

        var before = c.Array;
        foreach (var call in run.Calls)
        {
            var after = call["state_after"]!["array"]!.AsArray().Select(v => (int)v!).ToArray();
            Assert.Equal(c.Array.Order(), after.Order());
            var swapped = (bool)call["executed"]! && (string?)call["tool"] == "swap";
            if (!swapped)
            {
                Assert.Equal(before, after);
            }

            before = after;
        }

        var final = run.End["final_state"]!["array"]!.AsArray().Select(v => (int)v!).ToArray();
        Assert.Equal(before, final);
        Assert.Equal(final.SequenceEqual(final.Order()), outcome.Solved);
        Assert.Equal(run.Calls.Count(e => e["step"] is not null), outcome.Steps);
    }

    [Property(Arbitrary = [typeof(SortCases)], MaxTest = 50)]
    public void The_same_spec_and_responses_give_the_same_bytes(SortCase c)
    {
        var spec = Runs.Spec(Runs.Sort(c.Array), Limits);
        var (first, _) = RunLoops.Run(spec, c.Responses());
        var (second, _) = RunLoops.Run(spec, c.Responses());

        Assert.Equal(first.Text, second.Text);
        Assert.EndsWith("\n", first.Text);
        Assert.DoesNotContain("\r", first.Text);
        Assert.Equal(first.Events.Count, first.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
