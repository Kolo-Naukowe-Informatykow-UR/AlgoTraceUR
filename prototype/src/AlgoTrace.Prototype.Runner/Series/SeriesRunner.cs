using System.Text;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Runner;

// what the runner needs from the adapter of one run
public sealed record RunModel(
    IChatClient Client,
    JsonObject SettingsSent,
    bool StrictToolsSent,
    Func<CancellationToken, Task<LocalServerInfo?>> ProbeAsync);

public delegate RunModel ModelFactory(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run);

public enum SeriesEnd
{
    Complete,
    Partial,
    Budget,
    ProviderStopped,
    Interrupted,
}

// steps 5 to 10: one run at a time, provider queues one after another; a queue that waits for its daily limit
// lets the others go first
public sealed class SeriesRunner(
    LoadedSeries series,
    SeriesPlan plan,
    RunStore store,
    ModelFactory createModel,
    IClock clock,
    Func<TimeSpan, CancellationToken, Task> delay,
    JsonObject software,
    Action saveResults,
    TextWriter output)
{
    public const string Version = "0.1.0";

    readonly ExperimentConfig _config = series.Config;
    readonly BudgetGuard _budget = new(series.Config.Budget?.Amount, series.Config.Limits.MaxCostPerRun, store.AlreadySpent(plan));

    sealed class ProviderQueue(string provider, IEnumerable<PlannedRun> runs)
    {
        public string Provider => provider;

        public Queue<PlannedRun> Runs { get; } = new(runs);

        public DateTimeOffset PausedUntil { get; set; } = DateTimeOffset.MinValue;

        public bool Stopped { get; set; }
    }

    sealed record PlannedRun(Cell Cell, int Attempt);

    public async Task<SeriesEnd> RunAsync(int maxRuns, CancellationToken cancellationToken)
    {
        var queues = plan.Queues.Select(q => new ProviderQueue(q.Provider, Waiting(q.Cells))).ToList();
        var started = 0;
        while (queues.Where(q => !q.Stopped && q.Runs.Count > 0).MinBy(q => q.PausedUntil > clock.UtcNow ? q.PausedUntil : DateTimeOffset.MinValue) is { } queue)
        {
            if (started == maxRuns)
            {
                return SeriesEnd.Partial;
            }

            if (cancellationToken.IsCancellationRequested || !await PauseAsync(queue, cancellationToken))
            {
                return SeriesEnd.Interrupted;
            }

            var run = queue.Runs.Dequeue();
            var runId = plan.RunId(run.Cell, run.Attempt);
            // a model without a price costs nothing, so it needs no reservation
            var priced = run.Cell.Model.Price is not null;
            if (priced && !_budget.TryReserve(runId))
            {
                output.WriteLine($"budget: {_budget.Spent} spent, the next run could pass the limit");
                return SeriesEnd.Budget;
            }

            started++;
            var outcome = await ExecuteAsync(run, runId, cancellationToken);
            if (outcome is null || outcome.EndReason == EndReasons.Interrupted)
            {
                store.SetAside(runId, clock.UtcNow);
                return SeriesEnd.Interrupted;
            }

            _budget.Commit(runId, outcome.Cost?.Amount ?? 0);
            store.Close(runId);
            saveResults();
            output.WriteLine($"{runId} {run.Cell.Model.ModelKey} {run.Cell.InstanceId} attempt {run.Attempt}: " +
                             $"{outcome.EndReason}, {outcome.Steps} steps, {outcome.Turns} turns");
            AfterRun(queue, run, outcome);
        }

        return queues.Any(q => q.Stopped) ? SeriesEnd.ProviderStopped : SeriesEnd.Complete;
    }

    // steps 8 and 9
    void AfterRun(ProviderQueue queue, PlannedRun run, RunOutcome outcome)
    {
        if (outcome.ErrorKind == ErrorKinds.ProviderFunds)
        {
            queue.Stopped = true;
            output.WriteLine($"{queue.Provider}: no funds left, the queue stops with {queue.Runs.Count} runs waiting");
            return;
        }

        if (outcome.SupersededBy is not null)
        {
            queue.Runs.Enqueue(run with { Attempt = run.Attempt + 1 });
        }

        if (outcome.ErrorKind == ErrorKinds.DailyLimit)
        {
            queue.PausedUntil = new DateTimeOffset(clock.UtcNow.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        }
    }

    async Task<bool> PauseAsync(ProviderQueue queue, CancellationToken cancellationToken)
    {
        if (queue.PausedUntil <= clock.UtcNow)
        {
            return true;
        }

        output.WriteLine($"{queue.Provider}: daily limit, waiting until {queue.PausedUntil:yyyy-MM-dd HH:mm} UTC");
        try
        {
            await delay(queue.PausedUntil - clock.UtcNow, cancellationToken);
            queue.PausedUntil = DateTimeOffset.MinValue;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    IEnumerable<PlannedRun> Waiting(IEnumerable<Cell> cells) => cells
        .Select(c => (Cell: c, Status: store.Status(plan, c)))
        .Where(c => c.Status.State != CellState.Done)
        .Select(c => new PlannedRun(c.Cell, c.Status.Attempt));

    // step 7; null when the run was cancelled before the loop took over
    async Task<RunOutcome?> ExecuteAsync(PlannedRun run, string runId, CancellationToken cancellationToken)
    {
        var (cell, attempt) = run;
        store.SetAside(runId, clock.UtcNow);
        var model = createModel(cell.Model, _config.Retries.Api, new AdapterRunContext(
            runId, _config.Output.SaveRaw ? store.RawPath(runId) : null, (long?)cell.Instance["seed"]));
        using var client = model.Client;
        LocalServerInfo? server;
        try
        {
            server = cell.Model.Local is null ? null : await model.ProbeAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException e)
        {
            throw new RunnerException($"{cell.Model.ModelKey}: the local server does not answer ({e.Message})");
        }

        if (server is not null && server.Digest != cell.Model.ModelVersion)
        {
            throw new RunnerException($"{cell.Model.ModelKey}: the server has the digest {server.Digest ?? "(none)"}, " +
                                      $"the configuration model_version {cell.Model.ModelVersion}");
        }

        var spec = Spec(cell, attempt, runId, model, server);
        await using var file = new FileStream(store.PartialPath(runId), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        using var sink = new JsonlEventSink(writer);
        var outcome = await new RunLoop(clock).RunAsync(spec, client, sink, _budget.ForRun(runId), cancellationToken);
        await writer.FlushAsync(CancellationToken.None);
        file.Flush(flushToDisk: true);
        return outcome;
    }

    RunSpec Spec(Cell cell, int attempt, string runId, RunModel model, LocalServerInfo? server)
    {
        var header = software.DeepClone().AsObject();
        header["local_server"] = server is null
            ? null
            : new JsonObject
            {
                ["server"] = server.Server,
                ["server_version"] = server.ServerVersion,
                ["context_length"] = server.ContextLength,
                ["quantization"] = server.Quantization,
            };
        var limits = _config.Limits;
        var entry = cell.Model;
        return new RunSpec(
            new RunHeader(
                runId,
                attempt,
                _config.Series,
                _config.SeriesId,
                _config.Sha256,
                _config.Condition,
                entry.ModelKey,
                entry.Provider,
                entry.Model,
                entry.ModelVersion,
                entry.Api.ApiVersion,
                model.SettingsSent,
                entry.Settings.ParallelToolCalls,
                model.StrictToolsSent,
                cell.Repetition,
                ExperimentConfig.PriceOf(entry),
                Version,
                header),
            cell.Instance,
            series.Prompts[cell.Task.Task],
            cell.Task.ToolSet,
            cell.Task.CompareResultFormat,
            new RunLimits(
                cell.MaxSteps,
                limits.MaxErrors,
                limits.MaxReminders,
                limits.MaxOutputTokensPerTurn,
                limits.MaxCostPerRun,
                (int)entry.Timeouts.RequestTimeoutS,
                (int)entry.Timeouts.RunTimeoutS),
            Faults(cell),
            entry.Local is { } local ? local.ContextLength - entry.Settings.MaxOutputTokens : null,
            RetryRunId(cell, attempt));
    }

    // type and length from the configuration, the schedule from the instance
    FaultPlan? Faults(Cell cell) => _config.Faults is { } rule && cell.Instance["fault_schedule"] is { } schedule
        ? new FaultPlan(rule.FaultType, rule.FaultLength, rule.Message,
            (long)ExperimentConfig.Decimal(schedule["fault_seed"]), ExperimentConfig.Int(schedule["fault_position"]))
        : null;

    // the next attempt, unless the earlier ones used up max_run_retries; a daily limit uses none
    string? RetryRunId(Cell cell, int attempt)
    {
        var used = store.Attempts(plan, cell).Take(attempt - 1)
            .Count(log => log.EndReason == EndReasons.ApiError && log.ErrorType != ErrorKinds.DailyLimit);
        return used < _config.Retries.MaxRunRetries ? plan.RunId(cell, attempt + 1) : null;
    }
}
