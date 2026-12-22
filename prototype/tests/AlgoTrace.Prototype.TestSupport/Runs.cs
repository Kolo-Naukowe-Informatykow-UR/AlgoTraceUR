using System.Text;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.TestSupport;

// a clock that stands still until a test moves it
public sealed class FakeClock(DateTimeOffset start) : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = start;

    public void Advance(TimeSpan by) => UtcNow += by;
}

public sealed class FakeCostGuard(Func<int, decimal, bool> stop) : ICostGuard
{
    private int _turns;

    public bool StopAfterTurn(decimal runCostSoFar) => stop(++_turns, runCostSoFar);
}

// the lines of one run: written as jsonl, read back, every event checked against run-event.v2
public sealed class RecordedRun : IRunEventSink
{
    private readonly StringWriter _text = new();
    private readonly JsonlEventSink _sink;

    public RecordedRun()
    {
        _sink = new JsonlEventSink(_text);
    }

    public string Text => _text.ToString();

    public List<JsonObject> Events { get; } = [];

    public void Write(JsonObject runEvent)
    {
        var errors = ContractSchemas.Default.Errors(runEvent, "run-event");
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"{runEvent["event"]}: {string.Join("; ", errors)}\n{runEvent.ToJsonString()}");
        }

        _sink.Write(runEvent);
        Events.Add(JsonNode.Parse(JsonlEventSink.Line(runEvent))!.AsObject());
    }

    public JsonObject Start => Events.Single(e => (string?)e["event"] == "run_start");

    public JsonObject End => Events.Single(e => (string?)e["event"] == "run_end");

    public List<JsonObject> Turns => [.. Events.Where(e => (string?)e["event"] == "model_turn")];

    public List<JsonObject> Calls => [.. Events.Where(e => (string?)e["event"] == "tool_call")];

    public List<string?> Results => [.. Calls.Select(c => (string?)c["result"])];

    public JsonObject Counts => End["counts"]!.AsObject();
}

// what a series would give the environment, with defaults of the pilot
public static class Runs
{
    public static readonly DateTimeOffset Start = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    public static readonly RunLimits Limits = new(
        MaxSteps: 30, MaxErrors: 10, MaxReminders: 1, MaxOutputTokensPerTurn: 2048, MaxCostPerRun: 2.0m,
        RequestTimeoutS: 600, RunTimeoutS: 10800);

    public static JsonObject Sort(params int[] array) =>
        Instance(TaskFamilies.Sort, array.Length, new JsonObject { ["array"] = Json(array) }, null, null);

    public static JsonObject Hanoi(int n) => Instance(TaskFamilies.Hanoi, n, new JsonObject
    {
        ["pegs"] = new JsonArray(Json([.. Enumerable.Range(1, n).Reverse()]), new JsonArray(), new JsonArray()),
    }, null, null);

    public static JsonObject Search(int[] array, int target, int answer) => Instance(TaskFamilies.Search, array.Length,
        new JsonObject { ["array"] = Json(array), ["target"] = target }, answer >= 0, answer);

    public static RunSpec Spec(
        JsonObject instance,
        RunLimits? limits = null,
        string variant = PromptVariants.Main,
        FaultPlan? faults = null,
        int? contextBudgetTokens = null,
        string? retryRunId = null,
        Price? price = null)
    {
        var task = (string)instance["task"]!;
        var toolSet = task + "-v1";
        return new RunSpec(
            Header(faults is null ? "main" : "faults", price),
            instance,
            Prompt(task, variant),
            toolSet,
            task == TaskFamilies.Sort ? (variant == PromptVariants.CompareSymbols ? "symbols" : "words") : null,
            limits ?? Limits,
            faults,
            contextBudgetTokens,
            retryRunId);
    }

    public static RunHeader Header(string condition = "main", Price? price = null) => new(
        RunId: "0123456789abcdef",
        RunAttempt: 1,
        Series: "pilot",
        SeriesId: "test-series",
        ConfigSha256: new string('0', 64),
        Condition: condition,
        ModelKey: "fake-model",
        Provider: "ollama",
        ModelRequested: "fake-model",
        ModelVersion: "fake-model-1",
        ApiVersion: null,
        SettingsSent: new JsonObject { ["temperature"] = 0.8, ["max_tokens"] = 2048 },
        ParallelToolCalls: true,
        StrictTools: false,
        Repetition: 1,
        Price: price,
        RunnerVersion: "0.1.0",
        Software: Software());

    public static JsonObject Software() => new()
    {
        ["git_commit"] = null,
        ["git_dirty"] = null,
        ["runtime"] = ".NET 10.0",
        ["os"] = "test",
        ["lock_sha256"] = null,
        ["local_server"] = null,
    };

    // the files of prompts/p1/<variant>, a file the variant does not change from main
    public static PromptTemplates Prompt(string task, string variant = PromptVariants.Main)
    {
        return new PromptTemplates("p1", variant, "en", variant != PromptVariants.NoAnnouncement,
            Read("system.txt"), Read(task + ".txt"), Read("reminder.txt"));

        string Read(string file)
        {
            var path = RepoRoot.Combine("prototype", "prompts", "p1", variant, file);
            if (!File.Exists(path))
            {
                path = RepoRoot.Combine("prototype", "prompts", "p1", PromptVariants.Main, file);
            }

            return PromptText.FromFile(File.ReadAllText(path, Encoding.UTF8));
        }
    }

    public static JsonArray Json(IEnumerable<int> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static JsonObject Instance(string task, int n, JsonObject initial, bool? targetPresent, int? answer) => new()
    {
        ["schema_version"] = "2.0",
        ["instance_id"] = $"test-{task}-n{n}",
        ["series"] = "pilot",
        ["idx"] = 0,
        ["task"] = task,
        ["n"] = n,
        ["rep"] = 0,
        ["seed"] = 1,
        ["generator"] = null,
        ["initial_state"] = initial,
        ["target_present"] = targetPresent,
        ["answer"] = answer,
        ["fault_schedule"] = null,
        ["checks"] = null,
    };
}
