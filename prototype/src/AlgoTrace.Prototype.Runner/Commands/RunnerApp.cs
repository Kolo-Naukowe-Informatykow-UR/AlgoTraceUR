using System.Globalization;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// everything the commands take from outside; Composition fills it for the program, tests put fakes here
public sealed record RunnerServices(
    ModelFactory CreateModel,
    ModelFactory CreateOfflineModel,
    Func<string, bool> SupportsProvider,
    Func<string, string?> GetEnv,
    IClock Clock,
    Func<TimeSpan, CancellationToken, Task> Delay,
    TextReader In,
    TextWriter Out,
    TextWriter Error,
    string? SchemaFolder = null);

public sealed class RunnerApp(RunnerServices services)
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int BudgetReached = 2;
    public const int ProviderStopped = 3;
    public const int Interrupted = 130;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        try
        {
            var line = new CommandLine(args);
            return line.Command switch
            {
                "generate" => Generate(line),
                "validate" => Validate(line),
                "plan" => Plan(Open(line)),
                "rows" => Rows(Open(line)),
                _ => await RunSeriesAsync(Open(line), line, cancellationToken),
            };
        }
        catch (Exception e) when (e is RunnerException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            services.Error.WriteLine(e.Message);
            return Failed;
        }
    }

    // a validated configuration with its plan and its folder of runs
    sealed record Opened(
        LoadedSeries Series, SeriesPlan Plan, RunStore Store, string ResultsCsv, string Root, SchemaValidator Schemas);

    int Validate(CommandLine line)
    {
        var (series, _, _) = Load(line);
        if (line.Has("--check-keys"))
        {
            CheckKeys(series.Config.Models);
        }

        if (WithoutAdapter(series.Config.Models) is { Count: > 0 } unknown)
        {
            services.Error.WriteLine($"warning: the bench has no adapter for {string.Join(", ", unknown)}, only --offline works");
        }

        services.Out.WriteLine($"ok: {series.Config.SeriesId}, config_sha256 {series.Config.Sha256}");
        return Done;
    }

    int Plan(Opened open)
    {
        var (series, plan, store) = (open.Series, open.Plan, open.Store);
        services.Out.WriteLine($"{series.Config.SeriesId}, config_sha256 {series.Config.Sha256}, order seed {plan.OrderSeed}");
        foreach (var queue in plan.Queues)
        {
            services.Out.WriteLine($"queue {queue.Provider}: {queue.Cells.Count} runs");
            foreach (var cell in queue.Cells)
            {
                var status = store.Status(plan, cell);
                services.Out.WriteLine($"  {plan.RunId(cell, status.Attempt)} {cell.Model.ModelKey} {cell.InstanceId} " +
                                       $"repetition {cell.Repetition} attempt {status.Attempt} {status.State.ToString().ToLowerInvariant()}");
            }
        }

        WriteCosts(open);
        return Done;
    }

    int Rows(Opened open)
    {
        var problems = SaveResults(open);
        Summarize(open);
        return problems ? Failed : Done;
    }

    async Task<int> RunSeriesAsync(Opened open, CommandLine line, CancellationToken cancellationToken)
    {
        var (series, plan, store) = (open.Series, open.Plan, open.Store);
        var offline = line.Has("--offline");
        using var ownership = store.Lock();
        var pending = plan.Cells.Where(c => store.Status(plan, c).State != CellState.Done).ToList();
        var models = pending.Select(c => c.Model).Distinct().ToList();
        CheckSources(open, offline);
        if (!offline)
        {
            CheckProviders(models);
            CheckKeys(models);
        }

        WriteCosts(open);
        if (models.Any(m => m.Price is not null) && !line.Has("--yes") && !Confirmed(series.Config.SeriesId))
        {
            services.Error.WriteLine("not confirmed, nothing was run");
            return Failed;
        }

        var runner = new SeriesRunner(series, plan, store, offline ? services.CreateOfflineModel : services.CreateModel,
            services.Clock, services.Delay, SoftwareInfo.Collect(open.Root), () => WriteCsv(open, Results(open)), services.Out);
        var end = await runner.RunAsync(line.Number<int>("--max-runs") ?? int.MaxValue, cancellationToken);
        var problems = SaveResults(open);
        Summarize(open);
        return end switch
        {
            SeriesEnd.Interrupted => Interrupted,
            _ when problems => Failed,
            SeriesEnd.Budget => BudgetReached,
            SeriesEnd.ProviderStopped => ProviderStopped,
            _ => Done,
        };
    }

    int Generate(CommandLine line)
    {
        var sizes = new[] { TaskFamilies.Sort, TaskFamilies.Hanoi, TaskFamilies.Search }
            .ToDictionary(t => t, t => line.Numbers("--" + t));
        var rows = InstanceGenerator.Generate(new GeneratorSettings(
            line.Text("--series") ?? "pilot",
            line.Number<long>("--seed") ?? throw new RunnerException("generate needs --seed"),
            line.Number<long>("--fault-seed"),
            line.Number<int>("--reps") ?? 1,
            sizes));
        if (rows.Count == 0)
        {
            throw new RunnerException("generate needs sizes: --sort, --hanoi or --search");
        }

        var schemas = Schemas(line);
        var errors = rows.SelectMany(r => schemas.Errors(r, "instance").Select(e => $"{r["instance_id"]}: {e}")).ToList();
        if (errors.Count > 0)
        {
            throw new RunnerException(string.Join('\n', errors));
        }

        // instances are the source of truth of a series, so a file is never replaced
        var path = Path.GetFullPath(line.File);
        if (File.Exists(path))
        {
            throw new RunnerException($"{line.File} exists, instances are not overwritten");
        }

        AtomicFile.WriteText(path, string.Concat(rows.Select(r => JsonlEventSink.Line(r) + "\n")));
        services.Out.WriteLine($"{rows.Count} instances");
        return Done;
    }

    Opened Open(CommandLine line)
    {
        var (series, root, schemas) = Load(line);
        var output = Path.GetFullPath(line.Text("--out") ?? root);
        var plan = new SeriesPlan(series, line.Number<ulong>("--order-seed"));
        var store = new RunStore(Path.Combine(output, series.Config.Output.RunsDir));
        if (store.ForeignLogs(plan) is > 0 and var foreign)
        {
            services.Error.WriteLine($"warning: {foreign} logs in runs_dir belong to another version of the configuration");
        }

        return new Opened(series, plan, store, Path.Combine(output, series.Config.Output.ResultsCsv), root, schemas);
    }

    (LoadedSeries Series, string Root, SchemaValidator Schemas) Load(CommandLine line)
    {
        var root = Root(line);
        var schemas = Schemas(line);
        var loader = new SeriesLoader(schemas, root);
        var series = loader.Load(Path.GetFullPath(line.File));
        foreach (var warning in loader.Warnings)
        {
            services.Error.WriteLine("warning: " + warning);
        }

        return series is null ? throw new RunnerException(string.Join('\n', loader.Errors)) : (series, root, schemas);
    }

    SchemaValidator Schemas(CommandLine line) => new(services.SchemaFolder ?? Path.Combine(Root(line), "schemas"));

    // --root, or the repository above the current folder or the given file
    static string Root(CommandLine line)
    {
        if (line.Text("--root") is { } given)
        {
            return Path.GetFullPath(given);
        }

        foreach (var start in new[] { Directory.GetCurrentDirectory(), Path.GetDirectoryName(Path.GetFullPath(line.File)) })
        {
            for (var folder = start; folder is not null; folder = Path.GetDirectoryName(folder))
            {
                if (File.Exists(Path.Combine(folder, "schemas", "experiment-config.v2.schema.json")))
                {
                    return folder;
                }
            }
        }

        throw new RunnerException("no repository above the current folder, give --root");
    }

    void CheckKeys(IEnumerable<ModelEntry> models)
    {
        var missing = models.Select(m => m.Api.ApiKeyEnv).OfType<string>().Distinct()
            .Where(name => string.IsNullOrWhiteSpace(services.GetEnv(name))).ToList();
        if (missing.Count > 0)
        {
            throw new RunnerException($"no api key in the environment: {string.Join(", ", missing)}");
        }
    }

    void CheckProviders(IEnumerable<ModelEntry> models)
    {
        if (WithoutAdapter(models) is { Count: > 0 } unknown)
        {
            throw new RunnerException($"the bench has no adapter for: {string.Join(", ", unknown)}");
        }
    }

    List<string> WithoutAdapter(IEnumerable<ModelEntry> models) =>
        [.. models.Select(m => m.Provider).Distinct().Where(p => !services.SupportsProvider(p))];

    // a scripted run looks finished to a resumed series, so both kinds never share a folder
    static void CheckSources(Opened open, bool offline)
    {
        var mixed = open.Plan.Cells.SelectMany(c => open.Store.Attempts(open.Plan, c))
            .Any(log => log.ModelReturned is { } model && (model == ScriptedChatClient.Name) != offline);
        if (mixed)
        {
            throw new RunnerException(offline
                ? "runs_dir holds runs of real models, choose another folder with --out"
                : "runs_dir holds offline runs of the scripted model, choose another folder with --out");
        }
    }

    bool Confirmed(string seriesId)
    {
        services.Out.Write($"type {seriesId} to start: ");
        return services.In.ReadLine()?.Trim() == seriesId;
    }

    // one row per finished attempt: cells in the canonical order, then attempts
    static List<JsonObject> Results(Opened open) =>
        [.. open.Plan.Cells.SelectMany(c => open.Store.Attempts(open.Plan, c)).Select(ResultsWriter.Derive)];

    static void WriteCsv(Opened open, IEnumerable<JsonObject> rows) =>
        AtomicFile.WriteText(open.ResultsCsv, ResultsWriter.ToCsv(open.Schemas.ResultColumns, rows));

    // the csv again from the logs; every event and every row is checked against its schema
    bool SaveResults(Opened open)
    {
        var rows = Results(open);
        WriteCsv(open, rows);
        var logs = open.Plan.Cells.SelectMany(c => open.Store.Attempts(open.Plan, c));
        var problems = logs.SelectMany(log => log.Events.SelectMany((e, i) =>
                open.Schemas.Errors(e, "run-event").Select(error => $"{log.Start["run_id"]} line {i + 1}: {error}")))
            .Concat(rows.SelectMany(r => open.Schemas.Errors(r, "results-row").Select(error => $"row {r["run_id"]}: {error}")))
            .ToList();
        problems.ForEach(services.Error.WriteLine);
        return problems.Count > 0;
    }

    void WriteCosts(Opened open)
    {
        var (config, plan, store) = (open.Series.Config, open.Plan, open.Store);
        var states = plan.Cells.Select(c => (c.Model, store.Status(plan, c).State)).ToList();
        var priced = states.Count(s => s.State != CellState.Done && s.Model.Price is not null);
        services.Out.WriteLine($"{states.Count} runs: {states.Count(s => s.State == CellState.Done)} done, " +
                               $"{states.Count(s => s.State != CellState.Done)} to run");
        var upper = config.Limits.MaxCostPerRun is { } cost ? Text(priced * cost) : "unknown";
        services.Out.WriteLine($"highest cost of what is left: {(priced == 0 ? "0" : upper)}, spent: {Text(store.AlreadySpent(plan))}, " +
                               $"budget: {(config.Budget is { } budget ? $"{Text(budget.Amount)} {budget.Currency}" : "none")}");
    }

    // solved, tokens and cost by model, only from the rows
    void Summarize(Opened open)
    {
        foreach (var model in Results(open).GroupBy(r => (string)r["model_key"]!))
        {
            var last = model.Where(r => r["superseded_by"] is null).ToList();
            var errors = model.Count(r => (string?)r["end_reason"] == EndReasons.ApiError);
            services.Out.WriteLine($"{model.Key}: {last.Count(r => (bool)r["solved"]!)} of {last.Count} solved, {errors} api errors, " +
                                   $"{Sum(model, "input_tokens")} input and {Sum(model, "output_tokens")} output tokens, " +
                                   $"cost {Sum(model, "cost")} {model.Select(r => (string?)r["currency"]).FirstOrDefault(c => c is not null)}".TrimEnd());
        }
    }

    static string Sum(IEnumerable<JsonObject> rows, string column) =>
        rows.Select(r => r[column]).OfType<JsonNode>().Select(ExperimentConfig.Decimal).ToList() is { Count: > 0 } values
            ? Text(values.Sum())
            : "unknown";

    static string Text(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
