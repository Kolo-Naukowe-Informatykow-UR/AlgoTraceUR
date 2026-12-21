using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Experiments;

// one json setup for every file the sandbox writes or reads
public static class Json
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

// a grid of cells: every family and size, fault rate and repetition, on every model
public sealed record ExperimentSpec(
    string Name,
    int Repetitions,
    IReadOnlyList<double> FaultRates,
    IReadOnlyDictionary<string, IReadOnlyList<int>> Sizes);

public sealed record PlannedRun(RunSpec Spec, ModelSpec Model);

public sealed record ExperimentPlan(
    string Name,
    int Seed,
    IReadOnlyList<ModelSpec> Models,
    IReadOnlyList<ExperimentSpec> Experiments,
    RunLimits? Limits = null)
{
    public RunLimits RunLimits => Limits ?? new RunLimits();

    public static ExperimentPlan Load(string path)
    {
        var plan = JsonSerializer.Deserialize<ExperimentPlan>(File.ReadAllText(path), Json.Options)
            ?? throw new InvalidDataException($"{path} is empty");
        plan.Validate();
        foreach (var model in plan.Models)
        {
            if (!string.IsNullOrWhiteSpace(model.ApiKeyVariable))
            {
                Secrets.Protect(model.ApiKeyVariable);
            }
        }

        return plan;
    }

    public void Validate()
    {
        var problems = new List<string>();
        if (Models is not { Count: > 0 })
        {
            problems.Add("no models");
        }
        else
        {
            problems.AddRange(Models.GroupBy(model => model.Key).Where(group => group.Count() > 1).Select(group => $"model key '{group.Key}' is used twice"));
            foreach (var model in Models)
            {
                if (model.Provider is not (Providers.Gemini or Providers.Scripted))
                {
                    problems.Add($"model '{model.Key}': unknown provider '{model.Provider}'");
                }

                if (model.Provider == Providers.Gemini && string.IsNullOrWhiteSpace(model.ApiKeyVariable))
                {
                    problems.Add($"model '{model.Key}': apiKeyVariable is missing");
                }

                if (model.MaxAttempts < 1 || model.AttemptTimeoutMs < 1 || model.MinRequestIntervalMs < 0)
                {
                    problems.Add($"model '{model.Key}': maxAttempts and attemptTimeoutMs must be positive, minRequestIntervalMs must not be negative");
                }

                problems.AddRange((model.Scenarios ?? []).Where(scenario => !ScriptedChatClient.KnownScenarios.Contains(scenario))
                    .Select(scenario => $"model '{model.Key}': unknown scenario '{scenario}'"));
            }
        }

        if (Experiments is not { Count: > 0 })
        {
            problems.Add("no experiments");
        }
        else
        {
            foreach (var experiment in Experiments)
            {
                if (experiment.Repetitions < 1 || experiment.Repetitions > 99)
                {
                    problems.Add($"experiment '{experiment.Name}': repetitions must be 1..99");
                }

                if (experiment.FaultRates is not { Count: > 0 } || experiment.FaultRates.Any(rate => rate is < 0 or > 1))
                {
                    problems.Add($"experiment '{experiment.Name}': fault rates must be between 0 and 1");
                }

                foreach (var (family, sizes) in experiment.Sizes ?? new Dictionary<string, IReadOnlyList<int>>())
                {
                    if (!TaskFamilies.All.Contains(family))
                    {
                        problems.Add($"experiment '{experiment.Name}': unknown family '{family}'");
                    }

                    if (sizes.Any(size => size < 2 || family == TaskFamilies.Hanoi && size > 12))
                    {
                        problems.Add($"experiment '{experiment.Name}': bad size for '{family}'");
                    }
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("plan is not valid: " + string.Join("; ", problems));
        }
    }

    // all distinct instances the plan needs
    public IReadOnlyList<TaskInstance> CreateInstances() =>
        [.. Cells()
            .Select(cell => (cell.Family, cell.Size, cell.Repetition))
            .Distinct()
            .Select(cell => InstanceGenerator.Create(Seed, cell.Family, cell.Size, cell.Repetition))];

    // repetition outermost, so a stopped experiment still has whole early repetitions of every cell
    public IEnumerable<PlannedRun> Expand(string? modelKey = null)
    {
        var models = Models.Where(model => modelKey is null || model.Key == modelKey).ToList();
        foreach (var cell in Cells())
        {
            foreach (var model in models)
            {
                var percent = (int)Math.Round(cell.FaultRate * 100);
                var runId = string.Create(CultureInfo.InvariantCulture,
                    $"{cell.Experiment}-{model.Key}-{cell.Family}-{cell.Size}-r{cell.Repetition:00}-f{percent:00}");
                var instanceId = string.Create(CultureInfo.InvariantCulture, $"{cell.Family}-{cell.Size}-r{cell.Repetition:00}");
                yield return new PlannedRun(
                    new RunSpec(runId, cell.Experiment, model.Key, model.ModelId, cell.Family, cell.Size, cell.Repetition, cell.FaultRate, instanceId),
                    model);
            }
        }
    }

    private IEnumerable<(string Experiment, string Family, int Size, int Repetition, double FaultRate)> Cells()
    {
        var maxRepetitions = Experiments.Max(experiment => experiment.Repetitions);
        for (var repetition = 1; repetition <= maxRepetitions; repetition++)
        {
            foreach (var experiment in Experiments.Where(experiment => repetition <= experiment.Repetitions))
            {
                foreach (var family in TaskFamilies.All.Where(experiment.Sizes.ContainsKey))
                {
                    foreach (var size in experiment.Sizes[family])
                    {
                        foreach (var faultRate in experiment.FaultRates)
                        {
                            yield return (experiment.Name, family, size, repetition, faultRate);
                        }
                    }
                }
            }
        }
    }
}
