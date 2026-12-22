using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Environment.Tests;

// environment.md section 8, T1-T3: the turns of the example runs give the same lines, times aside
public sealed class ExampleRunTests
{
    static readonly IReadOnlyList<JsonNode?> Instances =
        ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, "instances.example.jsonl"));

    [Fact]
    public async Task T01_bubble_sort_of_the_example_gives_the_example_lines()
    {
        var expected = Example("run.bubble-sort-n5.jsonl");
        var (run, outcome, client) = await RunLoops.RunAsync(SpecOf(expected), Script.FromExample(expected));

        AssertSameLines(expected, run);
        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.Equal((19, 19), (outcome.Steps, outcome.Turns));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"compare":10,"swap":8,"done":1}"""),
            run.Counts["executed_by_tool"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[1,2,3,4,6]"), run.End["final_state"]!["array"]));
        Assert.Equal(19, client.Requests.Count);
    }

    [Fact]
    public async Task T02_edge_cases_of_the_example_give_the_example_lines()
    {
        var expected = Example("run.edge-cases-n3.jsonl");
        var (run, outcome, client) = await RunLoops.RunAsync(SpecOf(expected), Script.FromExample(expected));

        AssertSameLines(expected, run);
        Assert.Equal(EndReasons.StepLimit, outcome.EndReason);
        Assert.Equal("Error: position 3 is out of range. Valid positions are 0 to 2. The call was not executed.",
            run.Results[2]);
        Assert.Equal("reminder", (string?)run.Turns[3]["input_kind"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"type":"one_off","event_index":1}"""),
            run.Calls[3]["injected_fault"]));
        Assert.Null((int?)run.Calls[6]["step"]);
        Assert.Equal("step_limit", (string?)run.Calls[6]["skipped_reason"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"executed_by_tool":{"compare":3,"swap":1},"validation_errors":1,"by_validation_error":{"out_of_range":1},
             "injected_faults":1,"skipped_calls":1,"text_turns":1,"reminders":1,"parallel_turns":2}
            """), run.Counts));

        // the reminder of section 7 follows the turn without a call, the results of all calls follow a turn
        Assert.Equal(Runs.Prompt(TaskFamilies.Sort).Reminder, client.Requests[3][^1].Text);
        var results = client.Requests[1][^1];
        Assert.Equal(ChatRole.Tool, results.Role);
        Assert.Equal(["greater", "less"], results.Contents.OfType<FunctionResultContent>().Select(r => (string?)r.Result));
    }

    [Fact]
    public async Task T03_api_error_of_the_example_ends_the_run_without_a_model_turn()
    {
        var expected = Example("run.api-error-n3.jsonl");
        var end = expected[^1]!.AsObject();
        var script = Script.FromExample(expected)
            .Error(ErrorKinds.ApiError, "overloaded_error", (string)end["error"]!["message"]!);
        var (run, outcome, _) = await RunLoops.RunAsync(SpecOf(expected, (string)end["superseded_by"]!), script);

        AssertSameLines(expected, run);
        Assert.Equal((1, 1), (outcome.Steps, outcome.Turns));
        Assert.Single(run.Turns);
        Assert.Equal(EndReasons.ApiError, outcome.EndReason);
        Assert.Equal("overloaded_error", outcome.Error!.Type);
        Assert.Equal(ErrorKinds.ApiError, outcome.ErrorKind);
        Assert.Equal("6e6327bf7da2953e", outcome.SupersededBy);
    }

    [Fact]
    public async Task T03_provider_funds_is_not_repeated()
    {
        var expected = Example("run.api-error-n3.jsonl");
        var script = Script.FromExample(expected).Error(ErrorKinds.ProviderFunds, "billing_error", "no credit");
        var (run, outcome, _) = await RunLoops.RunAsync(SpecOf(expected, "6e6327bf7da2953e"), script);

        Assert.Equal(EndReasons.ApiError, outcome.EndReason);
        Assert.Null(run.End["superseded_by"]);
        Assert.Equal("billing_error", (string?)run.End["error"]!["type"]);
    }

    // the example hashes are placeholders: the run writes the hashes by the rule, the lines are compared without them
    static void AssertSameLines(IReadOnlyList<JsonNode?> expected, RecordedRun run)
    {
        var start = run.Start;
        var spec = SpecOf(expected);
        var instance = spec.Instance;
        var task = (string)instance["task"]!;
        var n = (int)instance["n"]!;
        Assert.Equal(ToolSet.For(spec.ToolSet, spec.Prompt.Variant).Sha256, (string?)start["tools"]!["sha256"]);
        Assert.Equal(PromptText.Sha256(PromptText.Fill(spec.Prompt.System, task, n), PromptText.Fill(spec.Prompt.Task, task, n)),
            (string?)start["prompt"]!["sha256"]);

        var copy = expected.Select(e => e?.DeepClone()).ToList();
        copy[0]!["tools"]!["sha256"] = (string?)start["tools"]!["sha256"];
        copy[0]!["prompt"]!["sha256"] = (string?)start["prompt"]!["sha256"];
        var differences = JsonlComparison.Differences(copy, [.. run.Events]);
        Assert.True(differences.Count == 0, string.Join("\n", differences));
    }

    static IReadOnlyList<JsonNode?> Example(string file) => ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, file));

    // what the series gave the environment for the example run, read back from its run_start
    static RunSpec SpecOf(IReadOnlyList<JsonNode?> records, string? retryRunId = null)
    {
        var start = records[0]!.AsObject();
        var instance = Instances.OfType<JsonObject>()
            .Single(i => (string?)i["instance_id"] == (string?)start["instance_id"]);
        var prompt = start["prompt"]!;
        var tools = start["tools"]!;
        var limits = start["limits"]!;
        var templates = Runs.Prompt((string)start["task"]!, (string)prompt["prompt_variant"]!) with
        {
            PromptId = (string)prompt["prompt_id"]!,
            Language = (string)prompt["language"]!,
            AnnouncementRequested = (bool)prompt["announcement_requested"]!,
        };
        var header = new RunHeader(
            (string)start["run_id"]!, (int)start["run_attempt"]!, (string)start["series"]!, (string)start["series_id"]!,
            (string)start["config_sha256"]!, (string)start["condition"]!, (string)start["model_key"]!,
            (string)start["provider"]!, (string)start["model_requested"]!, (string)start["model_version"]!,
            (string?)start["api_version"], start["settings_sent"]!.DeepClone().AsObject(),
            (bool)start["parallel_tool_calls"]!, (bool)start["strict_tools"]!, (int)start["repetition"]!,
            PriceOf(start["price"] as JsonObject), (string)start["runner_version"]!, start["software"]!.DeepClone().AsObject());
        var faults = start["faults"] is JsonObject f
            ? new FaultPlan((string)f["fault_type"]!, (int)f["fault_length"]!, (string)f["message"]!, (long)f["fault_seed"]!,
                (int)f["fault_position"]!)
            : null;
        return new RunSpec(header, instance, templates, (string)tools["tool_set"]!, (string?)tools["compare_result_format"],
            new RunLimits((int)limits["max_steps"]!, (int)limits["max_errors"]!, (int)limits["max_reminders"]!,
                (int)limits["max_output_tokens_per_turn"]!, (decimal?)limits["max_cost_per_run"],
                (int)limits["request_timeout_s"]!, (int)limits["run_timeout_s"]!),
            faults, null, retryRunId);
    }

    static Price? PriceOf(JsonObject? p) => p is null
        ? null
        : new Price((string)p["currency"]!, (decimal)p["input_per_mtok"]!, (decimal)p["cached_input_per_mtok"]!,
            (decimal)p["cache_write_per_mtok"]!, (decimal)p["output_per_mtok"]!, (string)p["valid_from"]!, (string)p["source"]!);
}
