using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Environment.Tests;

// environment.md section 8, T4-T13: validation, task families, limits and end reasons of the loop
public sealed class RunLoopTests
{
    const string FaultMessage = "Error: the tool is temporarily unavailable. The call was not executed.";

    [Fact]
    public async Task T04_validation_checks_in_the_order_of_the_protocol_with_its_texts()
    {
        var script = new Script()
            .Calls("foo {}", """compare {"i":0}""", """compare {"i":1.5,"j":0}""", """compare {"i":true,"j":0}""",
                """compare {"i":0,"j":3}""", """compare {"i":1,"j":1}""", "compare {i:0")
            .Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(3, 1, 2)), script);

        const string BadArguments =
            "Error: invalid arguments for compare. Expected arguments: i (integer), j (integer). The call was not executed.";
        Assert.Equal(
            ["unknown_tool", "bad_arguments", "bad_arguments", "bad_arguments", "out_of_range", "same_index", "bad_arguments", null],
            run.Calls.Select(c => (string?)c["validation_error"]));
        Assert.Equal(
            [
                "Error: unknown tool \"foo\". Available tools: compare, swap, done. The call was not executed.",
                BadArguments, BadArguments, BadArguments,
                "Error: position 3 is out of range. Valid positions are 0 to 2. The call was not executed.",
                "Error: i and j must be different. The call was not executed.",
                BadArguments, "accepted",
            ],
            run.Results);
        Assert.Null(run.Calls[6]["arguments"]);
        Assert.All(run.Calls, c => Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[3,1,2]"), c["state_after"]!["array"])));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"unknown_tool":1,"bad_arguments":4,"out_of_range":1,"same_index":1}"""),
            run.Counts["by_validation_error"]));

        // seven errors in a row are below max_errors, the run goes on to done
        Assert.Equal(EndReasons.DoneUnsolved, outcome.EndReason);
        Assert.Equal(2, outcome.Turns);
    }

    [Fact]
    public async Task T05_hanoi_checks_moves_and_ends_solved()
    {
        string[] moves =
        [
            "0,0", "1,2", "0,2", "0,2", "0,3",
            "0,1", "2,1", "0,2", "1,0", "1,2", "0,2",
        ];
        var script = new Script();
        foreach (var move in moves)
        {
            var pegs = move.Split(',');
            script.Calls($$"""move {"from_peg":{{pegs[0]}},"to_peg":{{pegs[1]}}}""");
        }

        script.Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Hanoi(3), Runs.Limits with { MaxSteps = 21 }), script);

        Assert.Equal(["same_peg", "empty_peg", null, "larger_on_smaller", null],
            run.Calls.Take(5).Select(c => (string?)c["validation_detail"]));
        Assert.Equal("Error: illegal move, peg 1 has no disks. The call was not executed.", run.Results[1]);
        Assert.Equal("ok", run.Results[2]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[[3,2],[],[1]]"), run.Calls[2]["state_after"]!["pegs"]));
        Assert.Equal("out_of_range", (string?)run.Calls[4]["validation_error"]);
        Assert.Equal("Error: peg 3 does not exist. Valid pegs are 0, 1 and 2. The call was not executed.", run.Results[4]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[[],[],[3,2,1]]"), run.End["final_state"]!["pegs"]));
        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(12, outcome.Steps);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"move":7,"done":1}"""), run.Counts["executed_by_tool"]));
        Assert.Equal(4, (int)run.Counts["validation_errors"]!);
    }

    [Theory]
    [InlineData(PromptVariants.HanoiState, "ok. Peg 0: [3, 2]. Peg 1: []. Peg 2: [1].")]
    [InlineData(PromptVariants.Main, "ok")]
    public async Task T06_hanoi_state_shows_the_pegs_after_a_move(string variant, string expected)
    {
        var script = new Script().Calls("""move {"from_peg":0,"to_peg":2}""").Calls("done");
        var (run, _, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Hanoi(3), variant: variant), script);

        Assert.Equal(expected, run.Results[0]);
        Assert.Equal(variant, (string?)run.Start["prompt"]!["prompt_variant"]);
    }

    static readonly int[] SearchArray = [3, 7, 9, 14, 18, 22, 25, 31, 36, 40, 44, 47, 51, 55, 58];

    [Fact]
    public async Task T07a_search_reads_and_answers()
    {
        var script = new Script().Calls("""read {"index":7}""").Calls("""done {"index":7}""");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Search(SearchArray, 31, 7)), script);

        Assert.Equal("31", run.Results[0]);
        Assert.Null(run.Calls[0]["state_after"]);
        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.True(outcome.Solved);
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["array"] = Runs.Json(SearchArray), ["target"] = 31 },
            run.End["final_state"]));
    }

    [Fact]
    public async Task T07b_search_answer_absent_when_present_is_unsolved()
    {
        var script = new Script().Calls("""done {"index":-1}""");
        var (_, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Search(SearchArray, 31, 7)), script);

        Assert.Equal(EndReasons.DoneUnsolved, outcome.EndReason);
        Assert.False(outcome.Solved);
    }

    [Fact]
    public async Task T07c_search_answer_out_of_range_then_right()
    {
        var script = new Script().Calls("""done {"index":15}""").Calls("""done {"index":7}""");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Search(SearchArray, 31, 7)), script);

        Assert.Equal("out_of_range", (string?)run.Calls[0]["validation_error"]);
        Assert.Equal("Error: 15 is not a valid answer. Give a position from 0 to 14, or -1. The call was not executed.",
            run.Results[0]);
        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(2, outcome.Steps);
    }

    [Fact]
    public async Task T08_calls_after_done_in_the_same_turn_are_steps_with_after_done()
    {
        var script = new Script().Calls("""swap {"i":0,"j":1}""", "done", """compare {"i":0,"j":1}""");
        var (run, outcome, client) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script);

        Assert.Equal(["ok", "accepted", "Error: the task has already ended. The call was not executed."], run.Results);
        Assert.Equal("after_done", (string?)run.Calls[2]["validation_error"]);
        Assert.False((bool)run.Calls[2]["executed"]!);
        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal(3, outcome.Steps);
        Assert.Single(client.Requests);
    }

    [Fact]
    public async Task T09_the_tenth_error_in_a_row_ends_the_run_and_skips_the_rest_of_the_turn()
    {
        const string Same = """compare {"i":0,"j":0}""";
        var script = new Script()
            .Calls(Same, Same, Same).Calls(Same, Same, Same).Calls(Same, Same, Same)
            .Calls(Same, """compare {"i":0,"j":1}""");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3, 5, 4)), script);

        Assert.Equal(EndReasons.TooManyErrors, outcome.EndReason);
        Assert.Equal((10, 4), (outcome.Steps, outcome.Turns));
        Assert.Equal("too_many_errors", (string?)run.Calls[^1]["skipped_reason"]);
        Assert.Equal(1, (int)run.Counts["skipped_calls"]!);
    }

    // run-settings.md section 8: done comes before step_limit
    [Fact]
    public async Task Done_on_the_last_allowed_step_ends_the_run_as_done()
    {
        var script = new Script().Calls("""swap {"i":0,"j":1}""").Calls("done");
        var (_, outcome, _) = await RunLoops.RunAsync(
            Runs.Spec(Runs.Sort(2, 1, 3), Runs.Limits with { MaxSteps = 2 }), script);

        Assert.Equal((EndReasons.DoneSolved, 2), (outcome.EndReason, outcome.Steps));
    }

    [Fact]
    public async Task T09_a_valid_call_resets_the_errors_in_a_row()
    {
        const string Same = """compare {"i":0,"j":0}""";
        var script = new Script()
            .Calls(Same, Same, Same, Same, Same).Calls("""compare {"i":0,"j":1}""")
            .Calls(Same, Same, Same, Same, Same).Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3, 5, 4)), script);

        Assert.Equal(EndReasons.DoneUnsolved, outcome.EndReason);
        Assert.Equal(10, (int)run.Counts["validation_errors"]!);
    }

    [Fact]
    public async Task T10a_a_second_answer_without_a_call_in_a_row_ends_the_run()
    {
        var script = new Script().Text("thinking").Text("still thinking");
        var (run, outcome, client) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script);

        Assert.Equal(EndReasons.NoToolCall, outcome.EndReason);
        Assert.Equal(2, outcome.Turns);
        Assert.Equal((1, 2), ((int)run.Counts["reminders"]!, (int)run.Counts["text_turns"]!));
        Assert.Equal(ProtocolTexts.Default.Block("7"), client.Requests[1][^1].Text);
    }

    [Fact]
    public async Task T10b_a_fourth_answer_without_a_call_in_the_run_ends_it()
    {
        const string Compare = """compare {"i":0,"j":1}""";
        var script = new Script()
            .Text("a").Calls(Compare).Text("b").Calls(Compare).Text("c").Calls(Compare).Text("d");
        var (run, outcome, client) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script);

        Assert.Equal(EndReasons.NoToolCall, outcome.EndReason);
        Assert.Equal(7, outcome.Turns);
        Assert.Equal((3, 4), ((int)run.Counts["reminders"]!, (int)run.Counts["text_turns"]!));
        Assert.Equal(["task", "reminder", "tool_results", "reminder", "tool_results", "reminder", "tool_results"],
            run.Turns.Select(t => (string?)t["input_kind"]));
        Assert.All(new[] { 1, 3, 5 }, i => Assert.Equal(ProtocolTexts.Default.Block("7"), client.Requests[i][^1].Text));
    }

    [Fact]
    public async Task T11_a_persistent_fault_hits_only_valid_calls_of_the_same_tool()
    {
        var script = new Script()
            .Calls("""compare {"i":0,"j":1}""", """compare {"i":1,"j":2}""", """compare {"i":2,"j":3}""",
                """swap {"i":0,"j":1}""", """compare {"i":0,"j":0}""", """compare {"i":3,"j":4}""",
                """compare {"i":4,"j":5}""", """compare {"i":5,"j":6}""")
            .Calls("done");
        var faults = new FaultPlan(FaultPlan.Persistent, 3, FaultMessage, 70261117, 3);
        var (run, _, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(3, 1, 2, 4, 5, 6, 7, 8, 9, 10), faults: faults), script);

        Assert.Equal([null, null, 1, null, null, 2, 3, null, null],
            run.Calls.Select(c => (int?)c["injected_fault"]?["event_index"]));
        Assert.Equal(FaultMessage, run.Results[2]);
        Assert.True((bool)run.Calls[3]["executed"]!);
        Assert.Equal("same_index", (string?)run.Calls[4]["validation_error"]);
        Assert.True((bool)run.Calls[7]["executed"]!);
        Assert.Equal((3, 1), ((int)run.Counts["injected_faults"]!, (int)run.Counts["validation_errors"]!));
        Assert.Equal(FaultPlan.Persistent, (string?)run.Start["faults"]!["fault_type"]);
    }

    [Theory]
    [InlineData(17900, true)]
    [InlineData(17880, false)]
    public async Task T12_a_local_model_ends_when_the_context_would_overflow(long input, bool ends)
    {
        const string Compare = """compare {"i":0,"j":1}""";
        var script = new Script()
            .Calls(Compare).Calls(Compare).Calls(Compare).Calls(Compare)
            .Calls(Compare).Usage(input, 30)
            .Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3), contextBudgetTokens: 18432), script);

        Assert.True((bool)run.Calls[4]["executed"]!);
        if (ends)
        {
            Assert.Equal(EndReasons.ContextExceeded, outcome.EndReason);
            Assert.Equal(5, outcome.Turns);
            Assert.Equal(ErrorKinds.ContextExceeded, (string?)run.End["error"]!["type"]);
        }
        else
        {
            Assert.Equal(EndReasons.DoneUnsolved, outcome.EndReason);
            Assert.Equal(6, outcome.Turns);
        }
    }

    [Fact]
    public async Task T13_the_cost_guard_ends_the_run_after_the_turn_and_solved_comes_from_the_state()
    {
        var script = new Script().Calls("""compare {"i":0,"j":1}""").Calls("""swap {"i":0,"j":1}""").Calls("done");
        var guard = new FakeCostGuard((turn, _) => turn == 2);
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script, costGuard: guard);

        Assert.Equal(EndReasons.CostLimit, outcome.EndReason);
        Assert.Equal(2, outcome.Turns);
        Assert.True(outcome.Solved);
        Assert.False((bool)run.End["done_called"]!);
    }

    [Fact]
    public async Task T13_the_run_time_ends_the_run_after_the_turn()
    {
        var clock = new FakeClock(Runs.Start);
        var script = new Script().Calls("""swap {"i":0,"j":1}""").Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script, clock,
            onRequest: request => clock.Advance(request == 1 ? TimeSpan.FromHours(3) : TimeSpan.Zero));

        Assert.Equal(EndReasons.TimeLimit, outcome.EndReason);
        Assert.Equal(1, outcome.Turns);
        Assert.True(outcome.Solved);
        Assert.Equal(3 * 3600 * 1000, (long)run.End["duration_ms"]!);
    }

    [Fact]
    public async Task The_cost_of_a_turn_follows_the_price_and_the_guard_gets_the_sum()
    {
        var price = new Price("USD", 1.0m, 0.1m, 1.25m, 5.0m, "2026-11-01", "https://example.com/pricing");
        var seen = new List<decimal>();
        var guard = new FakeCostGuard((_, cost) =>
        {
            seen.Add(cost);
            return false;
        });
        var script = new Script()
            .Calls("""compare {"i":0,"j":1}""").Usage(1000, 100, cachedInput: 400, cacheWrite: 200)
            .Calls("done").Usage(1000, 100, cachedInput: null, cacheWrite: null);
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3), price: price), script, costGuard: guard);

        // (600 * 1.0 + 400 * 0.1 + 200 * 1.25 + 100 * 5.0) / 1e6 = 0.00139; (1000 * 1.0 + 100 * 5.0) / 1e6 = 0.0015
        Assert.Equal(0.00139m, (decimal)run.Turns[0]["cost"]!["amount"]!);
        Assert.Equal([0.00139m], seen);
        Assert.Equal(0.00289m, outcome.Cost!.Amount);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"input":2000,"cached_input":400,"cache_write":200,"output":200,"reasoning":null}"""),
            run.End["usage_total"]));
    }

    [Fact]
    public async Task Without_a_price_the_cost_is_null()
    {
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), new Script().Calls("done"));

        Assert.Null(run.Turns[0]["cost"]);
        Assert.Null(run.End["cost"]);
        Assert.Null(outcome.Cost);
    }

    [Theory]
    [InlineData(ErrorKinds.DailyLimit, EndReasons.ApiError, "6e6327bf7da2953e")]
    [InlineData(ErrorKinds.ContextExceeded, EndReasons.ContextExceeded, null)]
    public async Task An_error_kind_of_the_adapter_ends_the_run(string kind, string endReason, string? supersededBy)
    {
        var script = new Script().Calls("""compare {"i":0,"j":1}""").Error(kind, kind, "failed");
        var (run, outcome, _) = await RunLoops.RunAsync(
            Runs.Spec(Runs.Sort(2, 1, 3), retryRunId: "6e6327bf7da2953e"), script);

        Assert.Equal(endReason, outcome.EndReason);
        Assert.Equal(1, outcome.Turns);
        Assert.Equal(supersededBy, (string?)run.End["superseded_by"]);
        Assert.Equal(kind, outcome.ErrorKind);
    }

    [Fact]
    public async Task Cancelling_ends_the_run_as_interrupted_with_its_end_line()
    {
        using var cancel = new CancellationTokenSource();
        var script = new Script().Calls("""compare {"i":0,"j":1}""").Calls("done");
        var (run, outcome, _) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), script,
            onRequest: request =>
            {
                if (request == 2)
                {
                    cancel.Cancel();
                }
            },
            cancel: cancel);

        Assert.Equal(EndReasons.Interrupted, outcome.EndReason);
        Assert.Equal("interrupted", (string?)run.End["error"]!["type"]);
        Assert.Equal(1, outcome.Turns);
    }

    [Fact]
    public async Task The_request_carries_the_tools_and_the_settings_of_the_contract()
    {
        var (_, _, client) = await RunLoops.RunAsync(Runs.Spec(Runs.Sort(2, 1, 3)), new Script().Calls("done"));

        var options = client.Options[0]!;
        Assert.Equal(["compare", "swap", "done"], options.Tools!.Select(t => t.Name));
        Assert.True(options.AllowMultipleToolCalls);
        Assert.Equal(2048, options.MaxOutputTokens);
        Assert.False((bool)options.AdditionalProperties![ChatKeys.StrictTools]!);
        Assert.Equal(2, client.Requests[0].Count);
        Assert.Equal(Microsoft.Extensions.AI.ChatRole.System, client.Requests[0][0].Role);
    }
}
