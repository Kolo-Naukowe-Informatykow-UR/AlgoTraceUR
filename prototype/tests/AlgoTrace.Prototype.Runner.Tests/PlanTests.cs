using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// runner.md T1, T2, T3 and T5: identifiers and the order of runs
public sealed class PlanTests
{
    const string PilotSha = "4795084a6fb8174236733e1a6e649337b0a98ce875bd3fa55592fa261219829a";

    [Theory]
    [InlineData("pilot-sort", PilotSha)]
    [InlineData("faults-sort", "a75735d18158450e0738679f1b7cce46f68320e4d477bb986640f5b3f50eed6b")]
    public void T1_config_sha256_of_the_examples(string name, string expected) =>
        Assert.Equal(expected, RunIds.ConfigSha256(Bench.Example(name)));

    [Fact]
    public void T2_a_number_form_key_order_and_spaces_do_not_change_the_hash()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot.Examples, "experiment-config.pilot-sort.json"));
        var reordered = Reversed(JsonNode.Parse(text.Replace("\"max_cost_per_run\": 2.0", "\"max_cost_per_run\":   2"))!);
        Assert.DoesNotContain("\"max_cost_per_run\":2.0", reordered.ToJsonString());
        Assert.Equal("output", reordered.AsObject().First().Key);
        Assert.Equal(PilotSha, RunIds.ConfigSha256(reordered.AsObject()));
    }

    [Theory]
    [InlineData("max_cost_per_run", "19d9c20d6858e824fe86e48fdd302448649238870e9a0eae322e86295141f3a6", "ff6056100b4a1d7b")]
    [InlineData("description", "273e639a088e45de073551ae72bb4dca1fa50d940bbd4a750e840e2bde859a16", "b038ef480250199e")]
    public void T2_b_c_every_change_of_the_content_changes_the_hash_and_the_run_id(string field, string sha256, string runId)
    {
        var config = Bench.Example("pilot-sort");
        if (field == "description")
        {
            config["description"] = (string)config["description"]! + " ";
        }
        else
        {
            config["limits"]!["max_cost_per_run"] = 2.5;
        }

        Assert.Equal(sha256, RunIds.ConfigSha256(config));
        var plan = Plan(config);
        Assert.Equal(runId, plan.RunId(plan.Cells[0], 1));
    }

    [Fact]
    public void T3_run_ids_of_the_attempts_of_one_cell()
    {
        var plan = Plan(Bench.Example("faults-sort"));
        var cell = Assert.Single(plan.Cells);
        Assert.Equal(["bad99684456c9b54", "6e6327bf7da2953e", "1ea8b8b75b3e49b3", "cfb62beb46a07e5a"],
            Enumerable.Range(1, 4).Select(a => plan.RunId(cell, a)));
    }

    [Fact]
    public void T3_plan_of_the_pilot_example_has_one_run_in_each_queue()
    {
        var plan = Plan(Bench.Example("pilot-sort"));
        Assert.Equal(
            [("ollama", "qwen3-8b", "2821d1679b18acbf"), ("anthropic", "claude-haiku-5-5", "aaa9069f9ec4b9ec")],
            plan.Queues.Select(q => (q.Provider, Assert.Single(q.Cells).Model.ModelKey, plan.RunId(q.Cells[0], 1))));
    }

    [Fact]
    public void T5_split_mix_64_with_seed_0()
    {
        var random = new SplitMix64(0);
        Assert.Equal([0xe220a8397b1dcdaf, 0x6e789e6aa1b965f4, 0x06c45d188009454f],
            new[] { random.Next(), random.Next(), random.Next() });
    }

    [Theory]
    [InlineData(5, 20261120, new[] { 4, 3, 1, 2, 5 })]
    [InlineData(5, 20261121, new[] { 1, 2, 3, 4, 5 })]
    [InlineData(10, 20261120, new[] { 4, 2, 9, 1, 7, 8, 6, 3, 10, 5 })]
    public void T5_the_order_seed_gives_the_same_order_every_time(int count, int seed, int[] expected)
    {
        var items = Enumerable.Range(1, count).ToList();
        Assert.Equal(expected, OrderShuffler.Shuffle(items, (ulong)seed));
        Assert.Equal(expected, OrderShuffler.Shuffle(items, (ulong)seed));
    }

    [Fact]
    public void T5_default_seed_comes_from_the_series_id() =>
        Assert.Equal(8650289694782333944UL, OrderShuffler.DefaultSeed("example-pilot-sort"));

    // the examples name sizes without an instance, which the loader refuses, so the plan is made without it
    static SeriesPlan Plan(JsonObject json)
    {
        var instances = File.ReadLines(Path.Combine(RepoRoot.Examples, "instances.example.jsonl"))
            .Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        return new SeriesPlan(new LoadedSeries(
            ExperimentConfig.FromJson(json),
            new Dictionary<string, IReadOnlyList<JsonObject>> { ["sort"] = instances },
            new Dictionary<string, PromptTemplates>()), orderSeed: null);
    }

    static JsonNode Reversed(JsonNode node) => node switch
    {
        JsonObject json => new JsonObject(json.Reverse().Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : (JsonNode?)Reversed(p.Value)))),
        JsonArray array => new JsonArray([.. array.Select(item => item is null ? null : Reversed(item))]),
        _ => node.DeepClone(),
    };
}
