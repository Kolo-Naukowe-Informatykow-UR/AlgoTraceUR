using Microsoft.Extensions.AI;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

public static class ToolRunner
{
    public static async Task<string?> Call(TaskEnvironment env, string name, params (string Key, object Value)[] args)
    {
        var tool = env.CreateTools().OfType<AIFunction>().Single(t => t.Name == name);
        var arguments = new AIFunctionArguments();
        foreach (var (key, value) in args)
        {
            arguments[key] = value;
        }

        var result = await tool.InvokeAsync(arguments, TestContext.Current.CancellationToken);
        return result?.ToString();
    }

    public static Task<string?> Two(TaskEnvironment env, string name, int a, int b, string first = "i", string second = "j") =>
        Call(env, name, (first, a), (second, b));
}

public class TaskEnvironmentTests
{
    private static TaskInstance SortInstance(params int[] items) =>
        new("sort-test", "sort", items.Length, 1, items, null, null, null, 0, null, 100);

    private static TaskInstance SearchInstance(int[] values, int target) =>
        new("search-test", "search", values.Length, 1, null, values, target, null, 0, null, 100);

    private static TaskInstance HanoiInstance(int disks) =>
        new("hanoi-test", "hanoi", disks, 1, null, null, null, disks, 0, null, 100);

    [Fact]
    public async Task SortSolvedThroughTools()
    {
        var env = TaskEnvironment.Create(SortInstance(4, 1, 3, 2, 5));
        Assert.False(env.Verify());
        var n = env.Instance.Size;
        for (var i = 1; i < n; i++)
        {
            for (var j = i; j > 0; j--)
            {
                var order = await ToolRunner.Two(env, "compare", j - 1, j);
                if (order == $"a[{j - 1}] > a[{j}]")
                {
                    Assert.Equal("ok", await ToolRunner.Two(env, "swap", j - 1, j));
                }
                else
                {
                    break;
                }
            }
        }

        Assert.True(env.Verify());
        Assert.False(env.IsFinished);
        Assert.Equal("finished", await ToolRunner.Call(env, "finish"));
        Assert.True(env.IsFinished);
        Assert.Equal("1,2,3,4,5", env.DescribeState());
        Assert.Equal("finish", env.FinalToolName);
    }

    [Fact]
    public async Task SortCompareText()
    {
        var env = TaskEnvironment.Create(SortInstance(3, 1, 2));
        Assert.Equal("a[0] > a[1]", await ToolRunner.Two(env, "compare", 0, 1));
        Assert.Equal("a[1] < a[2]", await ToolRunner.Two(env, "compare", 1, 2));
        Assert.Equal(0, env.StateChanges);
    }

    [Fact]
    public async Task SearchSolvedThroughTools()
    {
        int[] values = [3, 8, 15, 20, 31, 42, 50];
        var env = TaskEnvironment.Create(SearchInstance(values, 42));
        Assert.Equal("a[5] = 42", await ToolRunner.Call(env, "read", ("index", 5)));
        Assert.False(env.Verify());
        Assert.Equal("answered", await ToolRunner.Call(env, "answer", ("index", 5)));
        Assert.True(env.Verify());
        Assert.True(env.IsFinished);
        Assert.Equal(1, env.StateChanges);
        Assert.Equal("answer", env.FinalToolName);
    }

    [Fact]
    public async Task SearchWrongAnswerFailsVerify()
    {
        var env = TaskEnvironment.Create(SearchInstance([3, 8, 15], 8));
        await ToolRunner.Call(env, "answer", ("index", 0));
        Assert.True(env.IsFinished);
        Assert.False(env.Verify());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task HanoiSolvedRecursively(int disks)
    {
        var env = TaskEnvironment.Create(HanoiInstance(disks));
        var moves = 0;

        async Task Solve(int count, int from, int to, int via)
        {
            if (count == 0)
            {
                return;
            }

            await Solve(count - 1, from, via, to);
            Assert.Equal("ok", await ToolRunner.Two(env, "move", from, to, "from", "to"));
            moves++;
            await Solve(count - 1, via, to, from);
        }

        await Solve(disks, 0, 2, 1);
        Assert.Equal((1 << disks) - 1, moves);
        Assert.True(env.Verify());
        Assert.Equal("finished", await ToolRunner.Call(env, "finish"));
        Assert.True(env.IsFinished);
        Assert.Equal(moves + 1, env.StateChanges);
    }

    [Theory]
    [InlineData("sort", "compare", 0, 9, "index_out_of_range")]
    [InlineData("sort", "swap", -1, 1, "index_out_of_range")]
    [InlineData("sort", "compare", 2, 2, "same_index")]
    [InlineData("sort", "swap", 1, 1, "same_index")]
    [InlineData("hanoi", "move", 0, 3, "invalid_peg")]
    [InlineData("hanoi", "move", -1, 1, "invalid_peg")]
    [InlineData("hanoi", "move", 1, 1, "same_peg")]
    [InlineData("hanoi", "move", 1, 2, "empty_peg")]
    public async Task ValidationErrorsKeepState(string family, string tool, int a, int b, string category)
    {
        var env = family == "sort"
            ? TaskEnvironment.Create(SortInstance(3, 1, 2, 5, 4))
            : TaskEnvironment.Create(HanoiInstance(3));
        var before = env.DescribeState();
        var names = family == "sort" ? ("i", "j") : ("from", "to");

        var text = await ToolRunner.Two(env, tool, a, b, names.Item1, names.Item2);

        Assert.StartsWith($"error: {category}: ", text);
        Assert.Equal(0, env.StateChanges);
        Assert.Equal(before, env.DescribeState());
        Assert.False(env.IsFinished);
        Assert.Equal(1, env.ErrorCounts[category]);
    }

    [Fact]
    public async Task HanoiLargerOnSmaller()
    {
        var env = TaskEnvironment.Create(HanoiInstance(3));
        Assert.Equal("ok", await ToolRunner.Two(env, "move", 0, 1, "from", "to"));
        var before = env.DescribeState();
        var text = await ToolRunner.Two(env, "move", 0, 1, "from", "to");
        Assert.StartsWith("error: larger_on_smaller: ", text);
        Assert.Equal(1, env.StateChanges);
        Assert.Equal(before, env.DescribeState());
        Assert.Equal(1, env.ErrorCounts["larger_on_smaller"]);
    }

    [Fact]
    public async Task SearchOutOfRangeDoesNotFinish()
    {
        var env = TaskEnvironment.Create(SearchInstance([3, 8, 15], 8));
        Assert.StartsWith("error: index_out_of_range: ", await ToolRunner.Call(env, "read", ("index", 3)));
        Assert.StartsWith("error: index_out_of_range: ", await ToolRunner.Call(env, "answer", ("index", -1)));
        Assert.False(env.IsFinished);
        Assert.Equal(0, env.StateChanges);
        Assert.Equal(2, env.ErrorCounts["index_out_of_range"]);
    }

    [Theory]
    [InlineData("sort")]
    [InlineData("search")]
    [InlineData("hanoi")]
    public async Task CallAfterFinalToolIsRejected(string family)
    {
        var env = TaskEnvironment.Create(InstanceGenerator.Create(7, family, 5, 0));
        var final = family == "search"
            ? await ToolRunner.Call(env, "answer", ("index", 0))
            : await ToolRunner.Call(env, "finish");
        Assert.True(env.IsFinished);
        var changes = env.StateChanges;
        var state = env.DescribeState();

        var calls = new List<string?>
        {
            family == "search"
                ? await ToolRunner.Call(env, "read", ("index", 0))
                : family == "sort"
                    ? await ToolRunner.Two(env, "swap", 0, 1)
                    : await ToolRunner.Two(env, "move", 0, 1, "from", "to"),
            family == "search"
                ? await ToolRunner.Call(env, "answer", ("index", 0))
                : await ToolRunner.Call(env, "finish"),
        };

        Assert.NotNull(final);
        Assert.All(calls, c => Assert.StartsWith("error: already_finished: ", c));
        Assert.Equal(changes, env.StateChanges);
        Assert.Equal(state, env.DescribeState());
        Assert.Equal(2, env.ErrorCounts["already_finished"]);
    }

    [Fact]
    public void UnknownFamilyThrows()
    {
        var instance = new TaskInstance("x", "other", 1, 1, null, null, null, null, 0, null, 1);
        Assert.Throws<ArgumentException>(() => TaskEnvironment.Create(instance));
    }
}
