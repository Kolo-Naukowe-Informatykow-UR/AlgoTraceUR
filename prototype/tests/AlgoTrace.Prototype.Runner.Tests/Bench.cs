using System.Text.Json;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.TestSupport;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Runner.Tests;

// the runner on a temporary folder: example instances, empty prompt files, fake models, a fixed clock and no network
internal sealed class Bench : IDisposable
{
    public const string Instances = "schemas/examples/instances.example.jsonl";

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

    string _configPath = "";

    public Bench()
    {
        Write(Instances, File.ReadAllText(Path.Combine(RepoRoot.Examples, "instances.example.jsonl")));
        foreach (var name in new[] { "system", "sort", "reminder" })
        {
            Write($"experiments/prompts/p1/{name}.txt", "");
        }
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("algotrace-runner-").FullName;

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero));

    public Dictionary<string, string> Env { get; } = new() { ["ANTHROPIC_API_KEY"] = "test-key" };

    public StringWriter Out { get; } = new();

    public StringWriter Error { get; } = new();

    public string Input { get; set; } = "";

    // one entry for every adapter that was made
    public List<(ModelEntry Model, AdapterRunContext Run)> Created { get; } = [];

    public List<TimeSpan> Waits { get; } = [];

    // the answers of the n-th adapter (from 1); by default the model calls done at once
    public Func<int, IChatClient> Respond { get; set; } = _ => new Script().Calls("done").Client();

    public string? ServerDigest { get; set; }

    public string RunsDir { get; private set; } = "";

    public string ResultsCsv { get; private set; } = "";

    public static JsonObject Example(string name) => Read(RepoRoot.Examples, name);

    public static JsonObject Invalid(string name) => Read(RepoRoot.InvalidExamples, name);

    static JsonObject Read(string folder, string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(folder, $"experiment-config.{name}.json")))!.AsObject();

    // the pilot example cut to the size that has an instance; its config_sha256 differs from the example
    public static JsonObject Pilot()
    {
        var config = Example("pilot-sort");
        config["tasks"]![0]!["sizes"] = new JsonArray(new JsonObject { ["n"] = 5, ["max_steps"] = 30 });
        return config;
    }

    // runner.md T6: the pilot example with one local model, no budget and n 5
    public static JsonObject Resume()
    {
        var config = Pilot();
        config["series_id"] = "t-resume";
        config["budget"] = null;
        config["models"]!.AsArray().RemoveAt(1);
        return config;
    }

    public void Use(JsonObject config)
    {
        var id = (string)config["series_id"]!;
        _configPath = Write($"configs/{id}.json", config.ToJsonString(Indented) + "\n");
        RunsDir = Path.Combine(Root, (string)config["output"]!["runs_dir"]!);
        ResultsCsv = Path.Combine(Root, (string)config["output"]!["results_csv"]!);
    }

    // sorting instances of n 5 with the ids sort-n5-r0, sort-n5-r1, ...
    public void UseSortInstances(int count, Action<JsonObject>? change = null)
    {
        var example = JsonNode.Parse(File.ReadLines(Path.Combine(RepoRoot.Examples, "instances.example.jsonl")).ElementAt(1))!;
        Write(Instances, string.Concat(Enumerable.Range(0, count).Select(i =>
        {
            var row = example.DeepClone().AsObject();
            row["instance_id"] = $"sort-n5-r{i}";
            row["idx"] = i;
            row["rep"] = i;
            change?.Invoke(row);
            return row.ToJsonString() + "\n";
        })));
    }

    // the finished example run under another run_id
    public string WriteLog(string runId, string suffix = ".jsonl")
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot.Examples, "run.bubble-sort-n5.jsonl"));
        return Write(Path.GetRelativePath(Root, Path.Combine(RunsDir, runId + suffix)), text.Replace("2821d1679b18acbf", runId));
    }

    public string Write(string relative, string text)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public Task<int> RunAsync(string command, params string[] options) =>
        RunAsync(TestContext.Current.CancellationToken, command, options);

    public Task<int> RunAsync(CancellationToken cancellationToken, string command, params string[] options) =>
        new RunnerApp(Services()).RunAsync([command, _configPath, "--root", Root, .. options], cancellationToken);

    public JsonObject Log(string runId, string runEvent) => ContractFiles.ParseJsonl(File.ReadAllText(Path.Combine(RunsDir, runId + ".jsonl")))
        .Select(r => r!.AsObject()).Last(r => (string?)r["event"] == runEvent);

    public string[] Logs() => Directory.Exists(RunsDir)
        ? [.. Directory.GetFiles(RunsDir, "*.jsonl").Select(p => Path.GetFileNameWithoutExtension(p)!).Order(StringComparer.Ordinal)]
        : [];

    public string[] Rows() => [.. File.ReadAllText(ResultsCsv).Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1)];

    RunnerServices Services() => new(
        Create, Create, p => p is "ollama" or "anthropic", Env.GetValueOrDefault, Clock,
        (time, _) =>
        {
            Waits.Add(time);
            Clock.Advance(time);
            return Task.CompletedTask;
        },
        new StringReader(Input), Out, Error, RepoRoot.Schemas);

    RunModel Create(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run)
    {
        Created.Add((model, run));
        return new RunModel(
            Respond(Created.Count),
            new JsonObject { ["model"] = model.Model },
            model.Settings.StrictTools,
            _ => Task.FromResult<LocalServerInfo?>(model.Local is null
                ? null
                : new LocalServerInfo("ollama", "0.40.16", 20480, "Q4_K_M", ServerDigest ?? model.ModelVersion)));
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
