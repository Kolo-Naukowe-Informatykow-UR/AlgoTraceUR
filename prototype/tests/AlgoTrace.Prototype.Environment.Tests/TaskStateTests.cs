using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Environment.Tests;

// environment.md section 8, T4-T7 at the level of the state: order of checks, texts, states; the loop comes later
public sealed class TaskStateTests
{
    private const string NotExecuted = " The call was not executed.";

    private static SortState Sort(params int[] array) => new(array, ToolSet.For("sort-v1", PromptVariants.Main));

    private static HanoiState Hanoi(string variant = PromptVariants.Main) =>
        new([[3, 2, 1], [], []], ToolSet.For("hanoi-v1", variant));

    private static SearchState Search() =>
        new([3, 7, 9, 14, 18, 22, 25, 31, 36, 40, 44, 47, 51, 55, 58], 31, 7, ToolSet.For("search-v1", PromptVariants.Main));

    // validate, then apply when valid: the verdict and the result
    private static (CallCheck Check, string? Result) Call(ITaskState state, string tool, string? raw)
    {
        var arguments = CallArguments.Parse(raw);
        var check = state.Validate(tool, arguments);
        return (check, check.IsValid ? state.Apply(tool, arguments!) : check.Message);
    }

    [Fact]
    public void T04_validation_order_and_texts_for_sorting()
    {
        var state = Sort(3, 1, 2);
        var calls = new (string Tool, string Raw, string Error, string Message)[]
        {
            ("foo", "{}", "unknown_tool", "Error: unknown tool \"foo\". Available tools: compare, swap, done." + NotExecuted),
            ("compare", """{"i":0}""", "bad_arguments", BadCompare),
            ("compare", """{"i":1.5,"j":0}""", "bad_arguments", BadCompare),
            ("compare", """{"i":true,"j":0}""", "bad_arguments", BadCompare),
            ("compare", """{"i":0,"j":3}""", "out_of_range", "Error: position 3 is out of range. Valid positions are 0 to 2." + NotExecuted),
            ("compare", """{"i":1,"j":1}""", "same_index", "Error: i and j must be different." + NotExecuted),
            ("compare", "{i:0", "bad_arguments", BadCompare),
        };

        foreach (var (tool, raw, error, message) in calls)
        {
            var (check, result) = Call(state, tool, raw);
            Assert.Equal(error, check.Error);
            Assert.Null(check.Detail);
            Assert.Equal(message, result);
            Assert.Equal("""{"array":[3,1,2]}""", state.Snapshot()!.ToJsonString());
        }

        Assert.Null(CallArguments.Parse("{i:0"));
    }

    private const string BadCompare =
        "Error: invalid arguments for compare. Expected arguments: i (integer), j (integer)." + NotExecuted;

    [Theory]
    [InlineData("""{"i":1.0,"j":0}""")]
    [InlineData("""{"i":1e2,"j":0}""")]
    [InlineData("""{"i":"1","j":0}""")]
    [InlineData("""{"i":null,"j":0}""")]
    [InlineData("""{"i":0,"j":1,"k":2}""")]
    [InlineData("""{"i":0,"i":1,"j":2}""")]
    [InlineData("""{"i":[0],"j":1}""")]
    [InlineData("[0,1]")]
    [InlineData("")]
    [InlineData(null)]
    public void Values_that_are_not_integer_literals_are_bad_arguments(string? raw)
    {
        var (check, _) = Call(Sort(3, 1, 2), "swap", raw);

        Assert.Equal("bad_arguments", check.Error);
    }

    [Theory]
    [InlineData("""{"i":-1,"j":0}""", "-1")]
    [InlineData("""{"i":0,"j":-0}""", null)]
    [InlineData("""{"i":5,"j":-7}""", "5")]
    [InlineData("""{"i":1,"j":99999999999999999999}""", "99999999999999999999")]
    public void The_first_position_out_of_range_is_named(string raw, string? value)
    {
        var (check, result) = Call(Sort(3, 1, 2), "compare", raw);

        if (value is null)
        {
            Assert.Equal("same_index", check.Error);
            return;
        }

        Assert.Equal("out_of_range", check.Error);
        Assert.Equal($"Error: position {value} is out of range. Valid positions are 0 to 2." + NotExecuted, result);
    }

    [Fact]
    public void Swap_and_done_on_sorting()
    {
        var state = Sort(2, 1, 3);

        Assert.Equal("greater", Call(state, "compare", """{"i":0,"j":1}""").Result);
        Assert.Equal("ok", Call(state, "swap", """{"j":1,"i":0}""").Result);
        Assert.True(state.IsSolved);
        Assert.Equal("accepted", Call(state, "done", "{}").Result);
        Assert.Equal(
            "Error: invalid arguments for done. Expected arguments: none." + NotExecuted,
            Call(state, "done", """{"i":0}""").Result);
    }

    [Fact]
    public void Compare_symbols_returns_the_symbols()
    {
        var state = new SortState([1, 3, 2], ToolSet.For("sort-v1", PromptVariants.CompareSymbols), compareSymbols: true);

        Assert.Equal("<", Call(state, "compare", """{"i":0,"j":1}""").Result);
        Assert.Equal(">", Call(state, "compare", """{"i":1,"j":2}""").Result);
    }

    [Fact]
    public void Para_names_accepts_only_the_renamed_tools()
    {
        var state = new SortState([2, 1], ToolSet.For("sort-v1", PromptVariants.ParaNames));

        var (check, result) = Call(state, "compare", """{"i":0,"j":1}""");

        Assert.Equal("unknown_tool", check.Error);
        Assert.Equal("Error: unknown tool \"compare\". Available tools: check_pair, exchange, finish." + NotExecuted, result);
        Assert.Equal("greater", Call(state, "check_pair", """{"i":0,"j":1}""").Result);
        Assert.Equal(
            "Error: invalid arguments for exchange. Expected arguments: i (integer), j (integer)." + NotExecuted,
            Call(state, "exchange", "{}").Result);
        Assert.Equal("accepted", Call(state, "finish", "{}").Result);
    }

    [Fact]
    public void T05_hanoi_rules_and_texts()
    {
        var state = Hanoi();
        var errors = new (string Raw, string Error, string? Detail, string Message)[]
        {
            ("""{"from_peg":0,"to_peg":0}""", "illegal_move", "same_peg",
                "Error: illegal move, from_peg and to_peg must be different." + NotExecuted),
            ("""{"from_peg":1,"to_peg":2}""", "illegal_move", "empty_peg",
                "Error: illegal move, peg 1 has no disks." + NotExecuted),
        };
        foreach (var (raw, error, detail, message) in errors)
        {
            var (check, result) = Call(state, "move", raw);
            Assert.Equal((error, detail, message), (check.Error, check.Detail, result));
        }

        Assert.Equal("ok", Call(state, "move", """{"from_peg":0,"to_peg":2}""").Result);
        Assert.Equal("""{"pegs":[[3,2],[],[1]]}""", state.Snapshot()!.ToJsonString());

        var larger = Call(state, "move", """{"from_peg":0,"to_peg":2}""");
        Assert.Equal(("illegal_move", "larger_on_smaller"), (larger.Check.Error, larger.Check.Detail));
        Assert.Equal("Error: illegal move, a disk cannot be put on a smaller disk." + NotExecuted, larger.Result);

        var peg = Call(state, "move", """{"from_peg":0,"to_peg":3}""");
        Assert.Equal(("out_of_range", null), (peg.Check.Error, peg.Check.Detail));
        Assert.Equal("Error: peg 3 does not exist. Valid pegs are 0, 1 and 2." + NotExecuted, peg.Result);

        foreach (var (from, to) in new[] { (0, 1), (2, 1), (0, 2), (1, 0), (1, 2), (0, 2) })
        {
            Assert.False(state.IsSolved);
            Assert.Equal("ok", Call(state, "move", $$"""{"from_peg":{{from}},"to_peg":{{to}}}""").Result);
        }

        Assert.Equal("""{"pegs":[[],[],[3,2,1]]}""", state.Snapshot()!.ToJsonString());
        Assert.True(state.IsSolved);
        Assert.Equal("accepted", Call(state, "done", "{}").Result);
    }

    [Fact]
    public void Same_peg_comes_before_an_empty_peg_and_a_bad_peg_before_both()
    {
        var state = new HanoiState([[], [2, 1], []], ToolSet.For("hanoi-v1", PromptVariants.Main));

        Assert.Equal("same_peg", Call(state, "move", """{"from_peg":0,"to_peg":0}""").Check.Detail);
        Assert.Equal("out_of_range", Call(state, "move", """{"from_peg":-1,"to_peg":-1}""").Check.Error);
        Assert.Equal(
            "Error: peg 7 does not exist. Valid pegs are 0, 1 and 2." + NotExecuted,
            Call(state, "move", """{"from_peg":7,"to_peg":9}""").Result);
    }

    [Fact]
    public void T06_hanoi_state_returns_the_pegs()
    {
        Assert.Equal("ok. Peg 0: [3, 2]. Peg 1: []. Peg 2: [1].",
            Call(Hanoi(PromptVariants.HanoiState), "move", """{"from_peg":0,"to_peg":2}""").Result);
        Assert.Equal("ok", Call(Hanoi(), "move", """{"from_peg":0,"to_peg":2}""").Result);
    }

    [Fact]
    public void T07_search_reads_and_answers()
    {
        var a = Search();
        Assert.Equal("31", Call(a, "read", """{"index":7}""").Result);
        Assert.Null(a.Snapshot());
        Assert.Equal("accepted", Call(a, "done", """{"index":7}""").Result);
        Assert.True(a.IsSolved);

        var b = Search();
        Assert.Equal("accepted", Call(b, "done", """{"index":-1}""").Result);
        Assert.False(b.IsSolved);

        var c = Search();
        var (check, result) = Call(c, "done", """{"index":15}""");
        Assert.Equal("out_of_range", check.Error);
        Assert.Equal("Error: 15 is not a valid answer. Give a position from 0 to 14, or -1." + NotExecuted, result);
        Assert.False(c.IsSolved);
        Assert.Equal("accepted", Call(c, "done", """{"index":7}""").Result);
        Assert.True(c.IsSolved);
    }

    [Theory]
    [InlineData("read", """{"index":-1}""", "Error: position -1 is out of range. Valid positions are 0 to 14.")]
    [InlineData("read", """{"index":15}""", "Error: position 15 is out of range. Valid positions are 0 to 14.")]
    [InlineData("done", """{"index":-2}""", "Error: -2 is not a valid answer. Give a position from 0 to 14, or -1.")]
    [InlineData("done", "{}", "Error: invalid arguments for done. Expected arguments: index (integer).")]
    public void Search_rejects_positions_and_answers_out_of_range(string tool, string raw, string message)
    {
        Assert.Equal(message + NotExecuted, Call(Search(), tool, raw).Result);
    }

    [Fact]
    public void An_absent_target_is_found_by_done_minus_one()
    {
        var state = new SearchState([2, 4, 6], 5, -1, ToolSet.For("search-v1", PromptVariants.Main));

        Call(state, "done", """{"index":-1}""");

        Assert.True(state.IsSolved);
    }

    [Fact]
    public void States_are_built_from_the_example_instances()
    {
        var instances = ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, "instances.example.jsonl"))
            .Select(n => n!.AsObject()).ToDictionary(o => o["instance_id"]!.GetValue<string>());

        var sort = TaskStates.Create(instances["sort-n5-example"], ToolSet.For("sort-v1", PromptVariants.Main), "words");
        var hanoi = TaskStates.Create(instances["hanoi-n3-example"], ToolSet.For("hanoi-v1", PromptVariants.Main), null);
        var search = TaskStates.Create(instances["search-n15-example"], ToolSet.For("search-v1", PromptVariants.Main), null);

        Assert.Equal("""{"array":[4,6,3,1,2]}""", sort.Snapshot()!.ToJsonString());
        Assert.Equal("""{"pegs":[[3,2,1],[],[]]}""", hanoi.Snapshot()!.ToJsonString());
        Assert.Equal("23", search.Apply("read", JsonNode.Parse("""{"index":7}""")!.AsObject()));
        Assert.Throws<ArgumentException>(() =>
            TaskStates.Create(instances["hanoi-n3-example"], ToolSet.For("sort-v1", PromptVariants.Main), null));
    }

    [Fact]
    public void Only_a_valid_call_can_be_applied()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Sort(3, 1, 2).Apply("swap", JsonNode.Parse("""{"i":1,"j":1}""")!.AsObject()));
    }
}
