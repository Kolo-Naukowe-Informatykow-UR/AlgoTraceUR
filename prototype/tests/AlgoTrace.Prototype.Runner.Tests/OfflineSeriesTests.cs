using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// the program as it is composed, on the configurations of the repository, without keys and network
public sealed class OfflineSeriesTests : IDisposable
{
    static readonly string Configs = Path.Combine(RepoRoot.Prototype, "configs");

    readonly string _out = Directory.CreateTempSubdirectory("algotrace-offline-").FullName;
    readonly StringWriter _output = new();
    readonly StringWriter _errors = new();

    public void Dispose() => Directory.Delete(_out, recursive: true);

    [Fact]
    public async Task Every_configuration_of_the_repository_is_valid()
    {
        var configs = Directory.GetFiles(Configs, "*.json");
        Assert.NotEmpty(configs);
        foreach (var config in configs)
        {
            Assert.True(await RunAsync("validate", config) == 0, $"{config}: {_errors}");
        }

        Assert.Empty(_errors.ToString());
    }

    [Fact]
    public async Task The_offline_series_goes_from_plan_to_csv()
    {
        var config = Path.Combine(Configs, "offline-sort.json");
        Assert.Equal(0, await RunAsync("plan", config, "--out", _out));
        Assert.False(Directory.Exists(Path.Combine(_out, "data")));

        Assert.Equal(0, await RunAsync("run", config, "--yes", "--offline", "--out", _out, "--max-runs", "5"));
        Assert.Equal(0, await RunAsync("run", config, "--yes", "--offline", "--out", _out));

        var logs = Directory.GetFiles(Path.Combine(_out, "data", "runs", "offline-sort"), "*.jsonl");
        Assert.Equal(12, logs.Length);
        foreach (var log in logs)
        {
            Assert.All(ContractFiles.ReadRecords(log), r => Assert.Empty(ContractSchemas.Default.Errors(r, "run-event")));
        }

        var csv = Path.Combine(_out, "data", "results", "offline-sort.csv");
        var text = await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken);
        var rows = ContractFiles.ReadResultsCsv(text);
        Assert.Equal(12, rows.Count);
        Assert.All(rows, r => Assert.Empty(ContractSchemas.Default.Errors(r, "results-row")));
        Assert.All(rows, r => Assert.True((bool)r["solved"]!));
        Assert.Equal(0, await RunAsync("rows", config, "--out", _out));
        Assert.Equal(text, await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken));
        Assert.Empty(_errors.ToString());

        // scripted logs look finished, so real models may not go on in this folder
        Assert.Equal(1, await RunAsync("run", config, "--yes", "--out", _out));
    }

    [Fact]
    public async Task Generate_writes_an_instance_file_once()
    {
        var file = Path.Combine(_out, "instances", "a.jsonl");
        Assert.Equal(0, await RunAsync("generate", file, "--seed", "7", "--reps", "2", "--sort", "5,10", "--root", RepoRoot.Path));
        var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.Equal(4, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(7, (int)JsonNode.Parse(text.Split('\n')[0])!["seed"]!);
        Assert.Equal(1, await RunAsync("generate", file, "--seed", "8", "--sort", "5", "--root", RepoRoot.Path));
        Assert.Equal(text, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("fly", "a.json")]
    [InlineData("run", "a.json", "--fast")]
    [InlineData("run", "a.json", "--max-runs")]
    public async Task A_wrong_command_line_shows_the_usage(params string[] args)
    {
        Assert.Equal(1, await RunAsync(args));
        Assert.Contains("usage: algotrace", _errors.ToString());
    }

    Task<int> RunAsync(params string[] args) => new RunnerApp(Composition.Services() with
    {
        GetEnv = _ => null, Out = _output, Error = _errors,
    }).RunAsync(args, TestContext.Current.CancellationToken);
}
