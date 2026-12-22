using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Runner.Tests;

// runner.md T6, T7, T8, T11 and the exit codes: a series on fake models in a temporary folder
public sealed class SeriesTests : IDisposable
{
    static readonly string[] ResumeIds =
        ["124d725782558691", "8d086f53909243c8", "ffa026d0c765c12a", "eeb1e04c38416430", "1dc7e33d9db1d8d0"];

    static readonly string[] AttemptIds = ["bad99684456c9b54", "6e6327bf7da2953e", "1ea8b8b75b3e49b3", "cfb62beb46a07e5a"];

    readonly Bench _bench = new();

    public void Dispose() => _bench.Dispose();

    [Fact]
    public async Task T6_a_series_goes_on_after_3_of_5_runs()
    {
        _bench.UseSortInstances(5);
        _bench.Use(Bench.Resume());
        Assert.Equal("3abe1d9d0bcff8f7277aef4179f75d84e8a6e99131a571c111cabfd40d5b433b", RunIds.ConfigSha256(Bench.Resume()));
        var ready = ResumeIds[..3].Select(id => _bench.WriteLog(id)).ToDictionary(p => p, File.ReadAllBytes);

        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(ResumeIds[3..].Order(), _bench.Created.Select(c => c.Run.RunId).Order());
        Assert.All(ready, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Equal(ResumeIds, _bench.Rows().Select(r => r.Split(',')[3]));
    }

    [Fact]
    public async Task T6_an_interrupted_run_starts_again_under_its_run_id()
    {
        _bench.UseSortInstances(5);
        _bench.Use(Bench.Resume());
        foreach (var id in ResumeIds[..3])
        {
            _bench.WriteLog(id);
        }

        var partial = _bench.WriteLog(ResumeIds[3], ".jsonl.partial");
        var cut = File.ReadAllText(partial)[..5000];
        await File.WriteAllTextAsync(partial, cut, TestContext.Current.CancellationToken);

        Assert.Equal(0, await _bench.RunAsync("plan"));
        Assert.Contains($"{ResumeIds[3]} qwen3-8b sort-n5-r3 repetition 1 attempt 1 interrupted", _bench.Out.ToString());
        Assert.True(File.Exists(partial));
        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        var aside = Assert.Single(Directory.GetFiles(Path.Combine(_bench.RunsDir, "interrupted")));
        Assert.Equal($"{ResumeIds[3]}.20261120T090000000Z.jsonl", Path.GetFileName(aside));
        Assert.Equal(cut, await File.ReadAllTextAsync(aside, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(partial));
        Assert.Equal(1, (int)_bench.Log(ResumeIds[3], "run_start")["run_attempt"]!);
        Assert.Equal(5, _bench.Rows().Length);
    }

    [Fact]
    public async Task T7_a_run_with_api_error_is_repeated_as_the_next_attempt()
    {
        _bench.Use(Bench.Example("faults-sort"));
        _bench.Respond = n => n == 1
            ? Example("run.api-error-n3.jsonl").Error(ErrorKinds.ApiError, "overloaded_error", "Overloaded").Client()
            : Example("run.edge-cases-n3.jsonl").Client();

        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(AttemptIds[..2], _bench.Created.Select(c => c.Run.RunId));
        Assert.Equal(AttemptIds[1], (string?)_bench.Log(AttemptIds[0], "run_end")["superseded_by"]);
        Assert.Equal("overloaded_error", (string?)_bench.Log(AttemptIds[0], "run_end")["error"]!["type"]);

        // the times come from the clock of the test, everything else from the answers
        var expected = ContractFiles.ReadResultsCsv(File.ReadAllText(Path.Combine(RepoRoot.Examples, "results.example.csv"))).Skip(1);
        var actual = ContractFiles.ReadResultsCsv(await File.ReadAllTextAsync(_bench.ResultsCsv, TestContext.Current.CancellationToken));
        Assert.Equal(expected.Select(WithoutTimes), actual.Select(WithoutTimes));
    }

    [Fact]
    public async Task T7_attempt_2_that_fails_names_attempt_3()
    {
        _bench.Use(Bench.Example("faults-sort"));
        _bench.Respond = _ => new Script().Error(ErrorKinds.ApiError, "overloaded_error", "Overloaded").Client();

        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(AttemptIds[..3], _bench.Created.Select(c => c.Run.RunId));
        Assert.Equal([AttemptIds[1], AttemptIds[2], null],
            AttemptIds[..3].Select(id => (string?)_bench.Log(id, "run_end")["superseded_by"]));
    }

    [Fact]
    public async Task T7_a_daily_limit_waits_once_and_uses_no_repetition()
    {
        _bench.Use(Bench.Example("faults-sort"));
        _bench.Respond = n => n == 1
            ? new Script().Error(ErrorKinds.DailyLimit, ErrorKinds.DailyLimit, "Daily limit").Client()
            : new Script().Error(ErrorKinds.ApiError, "overloaded_error", "Overloaded").Client();

        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(AttemptIds, _bench.Created.Select(c => c.Run.RunId));
        Assert.Null(_bench.Log(AttemptIds[3], "run_end")["superseded_by"]);
        Assert.Equal(TimeSpan.FromHours(15), Assert.Single(_bench.Waits));
        Assert.Equal(4, _bench.Rows().Length);

        // the same count comes from the files alone
        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));
        Assert.Equal(4, _bench.Created.Count);
    }

    [Fact]
    public async Task A_daily_limit_of_one_provider_lets_the_others_go_first()
    {
        _bench.UseSortInstances(2);
        _bench.Use(Bench.Pilot());
        _bench.Respond = n => n == 1
            ? new Script().Error(ErrorKinds.DailyLimit, ErrorKinds.DailyLimit, "Daily limit").Client()
            : new Script().Calls("done").Client();

        Assert.Equal(0, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(["ollama", "anthropic", "anthropic", "ollama", "ollama"], _bench.Created.Select(c => c.Model.Provider));
        Assert.Single(_bench.Waits);
    }

    [Fact]
    public async Task T8_a_provider_without_funds_stops_only_its_queue()
    {
        _bench.UseSortInstances(3);
        var config = Bench.Pilot();
        var models = config["models"]!.AsArray();
        var ollama = models[0]!;
        models.RemoveAt(0);
        models.Add(ollama);
        _bench.Use(config);
        _bench.Respond = n => n == 1
            ? new Script().Error(ErrorKinds.ProviderFunds, "billing_error", "No credit").Client()
            : new Script().Calls("done").Client();

        Assert.Equal(3, await _bench.RunAsync("run", "--yes"));

        Assert.Equal(["anthropic", "ollama", "ollama", "ollama"], _bench.Created.Select(c => c.Model.Provider));
        Assert.Null(_bench.Log(_bench.Created[0].Run.RunId, "run_end")["superseded_by"]);
        Assert.Equal(4, _bench.Rows().Length);
    }

    [Fact]
    public async Task T11_an_interrupted_run_leaves_no_row_and_no_next_run()
    {
        _bench.UseSortInstances(2);
        _bench.Use(Bench.Resume());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _bench.Respond = _ => new Script().Calls("""compare {"i":0,"j":1}""").Calls("done").Client(request =>
        {
            if (request == 2)
            {
                stop.Cancel();
            }
        });

        Assert.Equal(130, await _bench.RunAsync(stop.Token, "run", "--yes"));

        Assert.Single(_bench.Created);
        Assert.Empty(_bench.Logs());
        Assert.Empty(_bench.Rows());
        var aside = Assert.Single(Directory.GetFiles(Path.Combine(_bench.RunsDir, "interrupted")));
        Assert.Equal(EndReasons.Interrupted, RunLog.Read(aside)!.EndReason);
    }

    [Fact]
    public async Task The_budget_stops_the_series_before_a_run_it_could_not_pay()
    {
        _bench.UseSortInstances(3);
        var config = Bench.Pilot();
        config["models"]!.AsArray().RemoveAt(0);
        config["budget"]!["amount"] = 2.5;
        _bench.Use(config);
        // 1.0 USD for one million input tokens
        _bench.Respond = _ => new Script().Calls("done").Usage(1_000_000, 0).Client();

        Assert.Equal(2, await _bench.RunAsync("run", "--yes"));

        Assert.Single(_bench.Created);
        Assert.Contains("budget: 1", _bench.Out.ToString());
        // spent money is read back from the logs
        Assert.Equal(2, await _bench.RunAsync("run", "--yes"));
        Assert.Single(_bench.Created);
    }

    [Theory]
    [InlineData("no\n", 1, 0)]
    [InlineData("example-pilot-sort\n", 0, 2)]
    public async Task A_model_with_a_price_needs_the_series_id_typed(string input, int code, int runs)
    {
        _bench.Use(Bench.Pilot());
        _bench.Input = input;
        Assert.Equal(code, await _bench.RunAsync("run"));
        Assert.Equal(runs, _bench.Created.Count);
    }

    [Fact]
    public async Task Max_runs_leaves_the_rest_for_the_next_call()
    {
        _bench.UseSortInstances(5);
        _bench.Use(Bench.Resume());
        Assert.Equal(0, await _bench.RunAsync("run", "--max-runs", "2"));
        Assert.Equal(2, _bench.Rows().Length);
        Assert.Equal(0, await _bench.RunAsync("run"));
        Assert.Equal(5, _bench.Created.Count);
        Assert.Equal(ResumeIds, _bench.Rows().Select(r => r.Split(',')[3]));
    }

    [Fact]
    public async Task A_second_runner_on_the_folder_is_refused()
    {
        _bench.UseSortInstances(1);
        _bench.Use(Bench.Resume());
        using (new RunStore(_bench.RunsDir).Lock())
        {
            Assert.Equal(1, await _bench.RunAsync("run"));
            Assert.Contains("another runner", _bench.Error.ToString());
        }

        Assert.Equal(0, await _bench.RunAsync("run"));
    }

    [Fact]
    public async Task A_local_model_of_another_build_is_refused()
    {
        _bench.UseSortInstances(1);
        _bench.Use(Bench.Resume());
        _bench.ServerDigest = "0000";
        Assert.Equal(1, await _bench.RunAsync("run"));
        Assert.Contains("the server has the digest 0000", _bench.Error.ToString());
        Assert.Empty(_bench.Logs());
    }

    [Fact]
    public async Task A_changed_configuration_starts_from_zero_with_a_warning()
    {
        _bench.UseSortInstances(1);
        _bench.Use(Bench.Resume());
        Assert.Equal(0, await _bench.RunAsync("run"));
        var changed = Bench.Resume();
        changed["description"] = "changed";
        _bench.Use(changed);
        Assert.Equal(0, await _bench.RunAsync("plan"));
        Assert.Contains("warning: 1 logs in runs_dir belong to another version", _bench.Error.ToString());
        Assert.Contains("1 runs: 0 done, 1 to run", _bench.Out.ToString());
    }

    [Fact]
    public async Task Offline_runs_and_runs_of_models_never_share_a_folder()
    {
        _bench.UseSortInstances(1);
        _bench.Use(Bench.Resume());
        Assert.Equal(0, await _bench.RunAsync("run"));
        Assert.Equal(1, await _bench.RunAsync("run", "--offline"));
        Assert.Contains("--out", _bench.Error.ToString());
    }

    [Fact]
    public async Task Rows_writes_the_same_csv_from_the_logs_again()
    {
        _bench.UseSortInstances(2);
        _bench.Use(Bench.Resume());
        Assert.Equal(0, await _bench.RunAsync("run"));
        var before = await File.ReadAllBytesAsync(_bench.ResultsCsv, TestContext.Current.CancellationToken);
        File.Delete(_bench.ResultsCsv);
        Assert.Equal(0, await _bench.RunAsync("rows"));
        Assert.Equal(before, await File.ReadAllBytesAsync(_bench.ResultsCsv, TestContext.Current.CancellationToken));
    }

    static Script Example(string name) => Script.FromExample(ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, name)));

    static string WithoutTimes(JsonObject row)
    {
        var copy = row.DeepClone().AsObject();
        foreach (var field in new[] { "started_at", "ended_at", "duration_ms" })
        {
            copy.Remove(field);
        }

        return copy.ToJsonString();
    }
}
