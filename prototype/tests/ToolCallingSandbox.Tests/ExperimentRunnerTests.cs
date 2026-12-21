using System.Text.Json;
using Google.GenAI;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

// generate and run in a temporary folder
public sealed class ExperimentRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcs-tests-" + Guid.NewGuid().ToString("N"));

    public ExperimentRunnerTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task RunWritesOneFilePerRunAndResumes()
    {
        var folder = Generate(ScriptedPlan());
        var output = new StringWriter();

        Assert.Equal(ExitCodes.Done, await Run(folder, output: output));
        var files = RunFiles(folder);
        Assert.Equal(8, files.Length);
        Assert.Empty(Directory.GetFiles(Path.Combine(folder, "runs"), "*.tmp"));
        var times = files.Select(File.GetLastWriteTimeUtc).ToList();

        var again = new StringWriter();
        Assert.Equal(ExitCodes.Done, await Run(folder, output: again));
        Assert.Equal(files, RunFiles(folder));
        Assert.Equal(times, RunFiles(folder).Select(File.GetLastWriteTimeUtc));
        Assert.Contains("8 already done", again.ToString());

        var record = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(files[0]), Json.Options)!;
        Assert.True(record.Success);
        Assert.NotEmpty(record.CallLog);
    }

    [Fact]
    public async Task ModelFilterAndMaxRunsLimitTheRuns()
    {
        var folder = Generate(ScriptedPlan());

        Assert.Equal(ExitCodes.Done, await Run(folder, model: "noisy", maxRuns: 3));

        var files = RunFiles(folder).Select(Path.GetFileName).ToList();
        Assert.Equal(3, files.Count);
        Assert.All(files, name => Assert.Contains("-noisy-", name));
        Assert.Equal(ExitCodes.BadOptions, await Run(folder, model: "missing"));
    }

    [Fact]
    public async Task DailyQuotaStopsWithCodeThreeAndNoRunFile()
    {
        var folder = Generate(ScriptedPlan());
        var quota = new ClientError(
            """{"error": {"code": 429, "details": [{"quotaId": "GenerateRequestsPerDayPerProjectPerModel-FreeTier"}]}}""",
            429, "RESOURCE_EXHAUSTED", new InvalidOperationException("inner"));

        var code = await Run(folder, clientFactory: (_, _) => new EndToEndTests.FailingClient(quota));

        Assert.Equal(ExitCodes.DailyQuota, code);
        Assert.Empty(RunFiles(folder));
        var stop = Assert.Single(File.ReadAllLines(Path.Combine(folder, "stops.log")));
        Assert.Contains("GenerateRequestsPerDayPerProjectPerModel-FreeTier", stop);
    }

    [Fact]
    public async Task ProviderErrorIsRepeatedOnceAndSavedWithoutTheKey()
    {
        const string variable = "TCS_TEST_PLAN_KEY";
        const string fakeKey = "fake-key-value-0987654321";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, fakeKey);
        try
        {
            var folder = Generate(ScriptedPlan() with
            {
                Models = [new ModelSpec("plain", Providers.Scripted, "scripted", variable)],
                Experiments = [new ExperimentSpec("e1", 1, [0], new Dictionary<string, IReadOnlyList<int>> { ["sort"] = [5] })],
            });
            var calls = 0;
            var output = new StringWriter();

            var code = await Run(folder, model: "plain", output: output, clientFactory: (_, _) =>
            {
                calls++;
                return new EndToEndTests.FailingClient(new ClientError($"bad key {fakeKey}", 400, "INVALID_ARGUMENT", new InvalidOperationException("inner")));
            });

            Assert.Equal(ExitCodes.Done, code);
            Assert.Equal(2, calls);
            var text = File.ReadAllText(Assert.Single(RunFiles(folder)));
            Assert.Contains(EndReasons.ProviderError, text);
            Assert.DoesNotContain(fakeKey, text);
            Assert.DoesNotContain(fakeKey, output.ToString());
            Assert.Contains("***", text);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public async Task MissingKeyGivesCodeTwoWithTheVariableName()
    {
        var plan = ScriptedPlan() with
        {
            Models = [new ModelSpec("gemini", Providers.Gemini, "gemini-test", "TCS_TEST_NO_SUCH_KEY", 6000)],
        };
        var folder = Generate(plan);
        var output = new StringWriter();

        Assert.Equal(ExitCodes.BadOptions, await Run(folder, output: output, useGateway: true));
        Assert.Contains("TCS_TEST_NO_SUCH_KEY", output.ToString());
    }

    [Fact]
    public void GenerateRefusesAFolderWithRuns()
    {
        var folder = Generate(ScriptedPlan());
        File.WriteAllText(Path.Combine(folder, "runs", "x.json"), "{}");

        Assert.Equal(ExitCodes.BadOptions, ExperimentRunner.Generate(WritePlan(ScriptedPlan()), folder, TextWriter.Null));
    }

    [Fact]
    public void ExpansionFollowsTheRunIdFormatAndSharesInstances()
    {
        var plan = ScriptedPlan() with
        {
            Experiments =
            [
                new ExperimentSpec("e1", 2, [0], new Dictionary<string, IReadOnlyList<int>> { ["sort"] = [5, 10], ["search"] = [7, 127], ["hanoi"] = [3, 4] }),
                new ExperimentSpec("e3", 2, [0.2], new Dictionary<string, IReadOnlyList<int>> { ["search"] = [127], ["hanoi"] = [4] }),
            ],
        };

        var runs = plan.Expand().ToList();

        Assert.Equal(32, runs.Count);
        Assert.Equal(24, runs.Count(run => run.Spec.Experiment == "e1"));
        Assert.Contains(runs, run => run.Spec.RunId == "e3-plain-hanoi-4-r02-f20" && run.Spec.InstanceId == "hanoi-4-r02");
        Assert.Equal(runs.Count, runs.Select(run => run.Spec.RunId).Distinct().Count());
        Assert.Equal(12, plan.CreateInstances().Count);
    }

    [Theory]
    [InlineData("offline.json", 30)]
    [InlineData("smoke.json", 8)]
    public void PlansInTheRepositoryAreValid(string file, int runs)
    {
        var plan = ExperimentPlan.Load(Path.Combine(RepositoryRoot(), "plans", file));

        Assert.Equal(runs, plan.Expand().Count());
    }

    [Fact]
    public void InvalidPlanIsRejected()
    {
        var plan = ScriptedPlan() with { Experiments = [new ExperimentSpec("bad", 1, [0], new Dictionary<string, IReadOnlyList<int>> { ["quicksort"] = [5] })] };

        Assert.Throws<InvalidDataException>(() => ExperimentPlan.Load(WritePlan(plan)));
    }

    [Fact]
    public void NegativeRequestIntervalIsNamedInTheError()
    {
        var plan = ScriptedPlan() with { Models = [new ModelSpec("plain", Providers.Scripted, "scripted", MinRequestIntervalMs: -1)] };

        var exception = Assert.Throws<InvalidDataException>(() => ExperimentPlan.Load(WritePlan(plan)));

        Assert.Contains("minRequestIntervalMs", exception.Message);
    }

    private static ExperimentPlan ScriptedPlan() => new(
        "test",
        20261123,
        [
            new ModelSpec("plain", Providers.Scripted, "scripted"),
            new ModelSpec("noisy", Providers.Scripted, "scripted", Scenarios: ["invalid-first", "multi-call"]),
        ],
        [new ExperimentSpec("e1", 2, [0], new Dictionary<string, IReadOnlyList<int>> { [TaskFamilies.Sort] = [5], [TaskFamilies.Hanoi] = [3] })],
        new RunLimits());

    private string WritePlan(ExperimentPlan plan)
    {
        var path = Path.Combine(_root, "plan-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(plan, Json.Options));
        return path;
    }

    private string Generate(ExperimentPlan plan)
    {
        var folder = Path.Combine(_root, "experiment-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(ExitCodes.Done, ExperimentRunner.Generate(WritePlan(plan), folder, TextWriter.Null));
        return folder;
    }

    private static Task<int> Run(
        string folder,
        string? model = null,
        int? maxRuns = null,
        TextWriter? output = null,
        Func<ModelSpec, TaskInstance, Microsoft.Extensions.AI.IChatClient>? clientFactory = null,
        bool useGateway = false) =>
        ExperimentRunner.RunAsync(folder, model, maxRuns, output ?? TextWriter.Null, TestContext.Current.CancellationToken,
            clientFactory ?? (useGateway ? null : ModelGateway.Create));

    private static string[] RunFiles(string folder) =>
        [.. Directory.GetFiles(Path.Combine(folder, "runs"), "*.json").Order(StringComparer.Ordinal)];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ToolCallingSandbox.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("repository root not found");
    }
}
