using System.Globalization;
using System.Text.Json;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Experiments;

// files of one experiment folder: plan.json, instances.json, runs/<run-id>.json, stops.log
public sealed class RunStore(string folder)
{
    public string Folder { get; } = Path.GetFullPath(folder);

    public string PlanPath => Path.Combine(Folder, "plan.json");

    public string InstancesPath => Path.Combine(Folder, "instances.json");

    public string RunsFolder => Path.Combine(Folder, "runs");

    public string StopsPath => Path.Combine(Folder, "stops.log");

    public bool HasRuns => Directory.Exists(RunsFolder) && Directory.EnumerateFiles(RunsFolder, "*.json").Any();

    public bool Exists(string runId) => File.Exists(RunPath(runId));

    public void WriteSetup(string planText, IReadOnlyList<TaskInstance> instances)
    {
        Directory.CreateDirectory(RunsFolder);
        File.WriteAllText(PlanPath, planText);
        File.WriteAllText(InstancesPath, JsonSerializer.Serialize(instances, Json.Options));
    }

    public ExperimentPlan LoadPlan() => ExperimentPlan.Load(PlanPath);

    public IReadOnlyDictionary<string, TaskInstance> LoadInstances() =>
        (JsonSerializer.Deserialize<List<TaskInstance>>(File.ReadAllText(InstancesPath), Json.Options) ?? [])
            .ToDictionary(instance => instance.InstanceId);

    // a run file appears whole or not at all
    public void Save(RunRecord record)
    {
        var final = RunPath(record.Spec.RunId);
        var temporary = final + ".tmp";
        File.WriteAllText(temporary, Secrets.Redact(JsonSerializer.Serialize(record, Json.Options)));
        File.Move(temporary, final, overwrite: false);
    }

    public IReadOnlyList<RunRecord> LoadRuns() =>
        Directory.Exists(RunsFolder)
            ? [.. Directory.EnumerateFiles(RunsFolder, "*.json").Order(StringComparer.Ordinal)
                .Select(path => JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(path), Json.Options)!)]
            : [];

    // leftovers of a run that was killed while writing
    public void RemoveTemporaryFiles()
    {
        if (Directory.Exists(RunsFolder))
        {
            foreach (var path in Directory.EnumerateFiles(RunsFolder, "*.tmp"))
            {
                File.Delete(path);
            }
        }
    }

    public void AppendStop(string modelKey, string runId, string quotaId, string message) =>
        File.AppendAllText(StopsPath, Secrets.Redact(string.Join('\t',
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            modelKey,
            runId,
            quotaId,
            message.ReplaceLineEndings(" "))) + Environment.NewLine);

    private string RunPath(string runId) => Path.Combine(RunsFolder, runId + ".json");
}
