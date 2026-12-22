using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// runner.md T4 and T12 and the other rules of section 5 step 1: a wrong series starts nothing
public sealed class ValidationTests : IDisposable
{
    readonly Bench _bench = new();

    public void Dispose() => _bench.Dispose();

    [Theory]
    [InlineData("api-key-in-file", "/models/1/api")]
    [InlineData("full-with-pilot-variant", "/prompt/prompt_variant")]
    [InlineData("key-instead-of-env-name", "/models/1/api/api_key_env")]
    [InlineData("main-with-faults", "/faults")]
    [InlineData("no-announcement-with-request", "/prompt/announcement_requested")]
    [InlineData("one-off-length-3", "/faults")]
    public async Task T4_rejected_configurations_name_the_place_and_never_a_key(string name, string place)
    {
        _bench.Use(Bench.Invalid(name));

        Assert.Equal(1, await _bench.RunAsync("validate"));
        Assert.Equal(1, await _bench.RunAsync("run", "--yes"));

        var output = _bench.Error.ToString() + _bench.Out;
        Assert.Contains($".json: {place} ", output);
        Assert.DoesNotContain("do-not-put-keys-here", output);
        Assert.DoesNotContain("my-secret-key-value", output);
        Assert.Empty(_bench.Created);
        Assert.False(Directory.Exists(_bench.RunsDir));
    }

    [Fact]
    public async Task T12_a_missing_key_stops_the_runs_of_every_provider()
    {
        _bench.Use(Bench.Pilot());
        _bench.Env.Clear();

        Assert.Equal(1, await _bench.RunAsync("run", "--yes"));

        Assert.Contains("ANTHROPIC_API_KEY", _bench.Error.ToString());
        Assert.Empty(_bench.Created);
        Assert.Empty(_bench.Logs());
    }

    [Fact]
    public async Task T12_b_an_instance_that_failed_its_checks_stops_the_series()
    {
        _bench.UseSortInstances(2, row =>
        {
            if ((int)row["idx"]! == 1)
            {
                // only a generated instance has checks
                row["seed"] = 1;
                row["generator"] = JsonNode.Parse("""{"name":"test","version":"1","base_seed":1,"base_fault_seed":null}""");
                row["checks"] = JsonNode.Parse("""{"checked":["permutation","not_sorted"],"failed":["not_sorted"]}""");
            }
        });

        await Rejects(Bench.Resume(), "sort-n5-r1 failed the checks not_sorted");
    }

    [Fact]
    public async Task Validate_accepts_the_pilot_example_and_checks_keys_only_when_asked()
    {
        _bench.Use(Bench.Pilot());
        _bench.Env.Clear();

        Assert.Equal(0, await _bench.RunAsync("validate"));
        Assert.Equal(1, await _bench.RunAsync("validate", "--check-keys"));
        Assert.Contains("no api key in the environment: ANTHROPIC_API_KEY", _bench.Error.ToString());
    }

    // the example itself: its sizes 10 and 20 have no instance
    [Fact]
    public async Task Every_size_needs_an_instance()
    {
        await Rejects(Bench.Example("pilot-sort"), "no instance of sort with n = 10", "no instance of sort with n = 20");
    }

    [Fact]
    public async Task All_errors_of_the_configuration_are_listed_at_once()
    {
        var config = Bench.Pilot();
        config["models"]![0]!["local"] = null;
        config["models"]![1]!["api"]!["api_key_env"] = null;
        config["models"]![1]!["model_key"] = "qwen3-8b";
        config["budget"]!["currency"] = "EUR";
        config["limits"]!["max_cost_per_run"] = null;
        config["prompt"]!["system_file"] = "experiments/prompts/p1/none.txt";

        await Rejects(config,
            "/models: model_key qwen3-8b is repeated",
            "/models/0/local",
            "/models/1/api/api_key_env",
            "/models/1/price/currency: USD differs from the budget in EUR",
            "/limits/max_cost_per_run",
            "experiments/prompts/p1/none.txt: file not found");
    }

    [Theory]
    [InlineData("tool_set", "hanoi-v1", "tool_set hanoi-v1 belongs to another task")]
    [InlineData("instances_file", "schemas/../secret.jsonl", "a path must stay inside the repository")]
    public async Task A_task_entry_must_fit(string field, string value, string message)
    {
        var config = Bench.Pilot();
        config["tasks"]![0]![field] = value;
        await Rejects(config, message);
    }

    [Theory]
    [InlineData("idx", "0", "has idx 0, its line number from 0 is 1")]
    [InlineData("series", "\"full\"", "belongs to the series full")]
    [InlineData("rep", "-1", "line 2")]
    [InlineData("instance_id", "\"sort-n5-r0\"", "instance_id sort-n5-r0 is repeated")]
    [InlineData("initial_state", """{"array":[2,1,3]}""", "has a state of another size than n")]
    public async Task Instance_rows_are_checked(string field, string value, string message)
    {
        _bench.UseSortInstances(2, row =>
        {
            if ((string)row["instance_id"]! == "sort-n5-r1")
            {
                row[field] = JsonNode.Parse(value);
            }
        });

        await Rejects(Bench.Resume(), message);
    }

    [Fact]
    public async Task The_condition_faults_needs_a_schedule_in_every_instance()
    {
        var config = Bench.Example("faults-sort");
        config["tasks"]![0]!["sizes"] = new JsonArray(new JsonObject { ["n"] = 5, ["max_steps"] = 30 });
        await Rejects(config, "sort-n5-example has no fault_schedule");
    }

    [Theory]
    [InlineData("\uFEFF{}", "byte order mark")]
    [InlineData("{\r\n}", "line ends must be lf")]
    [InlineData("""{"series":"pilot","series":"full"}""", "series")]
    [InlineData("[]", "not a json object")]
    public void A_file_of_the_contract_is_read_strictly(string text, string message)
    {
        var path = _bench.Write("file.json", text);
        var errors = new List<string>();

        var read = ContractFile.ReadText(path, "file.json", errors);
        Assert.Null(read is null ? null : ContractFile.ParseObject(read, "file.json", errors));

        Assert.Contains(message, Assert.Single(errors));
    }

    [Fact]
    public void The_file_name_is_the_series_id()
    {
        var path = _bench.Write("configs/other.json", Bench.Pilot().ToJsonString());
        var loader = new SeriesLoader(new SchemaValidator(RepoRoot.Schemas), _bench.Root);
        Assert.Null(loader.Load(path));
        Assert.Contains("example-pilot-sort.json", Assert.Single(loader.Errors));
    }

    // the errors of the runner agree with the validator of the tests on every invalid example of its schemas
    [Theory]
    [InlineData("instance", "instances.search-without-answer.jsonl")]
    [InlineData("instance", "instances.sort-with-pegs.jsonl")]
    [InlineData("run-event", "run.unknown-event.jsonl")]
    [InlineData("run-event", "run.local-time.jsonl")]
    public void The_runner_rejects_invalid_records(string schema, string file)
    {
        var schemas = new SchemaValidator(RepoRoot.Schemas);
        Assert.Contains(ContractFiles.ReadRecords(Path.Combine(RepoRoot.InvalidExamples, file)), r => schemas.Errors(r, schema).Count > 0);
    }

    async Task Rejects(JsonObject config, params string[] messages)
    {
        _bench.Use(config);
        Assert.Equal(1, await _bench.RunAsync("run", "--yes"));
        Assert.All(messages, m => Assert.Contains(m, _bench.Error.ToString()));
        Assert.Empty(_bench.Created);
        Assert.False(Directory.Exists(_bench.RunsDir));
    }
}
