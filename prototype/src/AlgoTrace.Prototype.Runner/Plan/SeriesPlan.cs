using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;

namespace AlgoTrace.Prototype.Runner;

// one place in the table model x instance x repetition; its attempts are separate runs
public sealed record Cell(ModelEntry Model, TaskEntry Task, JsonObject Instance, int Repetition)
{
    public string InstanceId => (string)Instance["instance_id"]!;

    public int N => ExperimentConfig.Int(Instance["n"]);

    public int MaxSteps => Task.Sizes.First(s => s.N == N).MaxSteps;
}

public sealed record ProviderCells(string Provider, IReadOnlyList<Cell> Cells);

// step 2: cells in the canonical order and one shuffled queue per provider
public sealed class SeriesPlan
{
    readonly ExperimentConfig _config;

    public SeriesPlan(LoadedSeries series, ulong? orderSeed)
    {
        _config = series.Config;
        OrderSeed = orderSeed ?? OrderShuffler.DefaultSeed(_config.SeriesId);
        Cells =
        [
            .. from model in _config.Models
               from task in _config.Tasks
               from instance in series.Instances[task.Task]
               where (string?)instance["task"] == task.Task &&
                     task.Sizes.Any(s => s.N == ExperimentConfig.Int(instance["n"]))
               from repetition in Enumerable.Range(1, _config.Repetitions)
               select new Cell(model, task, instance, repetition),
        ];
        Queues =
        [
            .. Cells.GroupBy(c => c.Model.Provider)
                .Select(g => new ProviderCells(g.Key, OrderShuffler.Shuffle([.. g], OrderSeed))),
        ];
    }

    public ulong OrderSeed { get; }

    public IReadOnlyList<Cell> Cells { get; }

    public IReadOnlyList<ProviderCells> Queues { get; }

    public string RunId(Cell cell, int attempt) => RunIds.RunId(
        _config.SeriesId, _config.Sha256, cell.Model.ModelKey, cell.InstanceId, cell.Repetition, attempt);
}
