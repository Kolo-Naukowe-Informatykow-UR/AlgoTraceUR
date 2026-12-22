using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// a checked configuration with its instances and prompt texts by task family
public sealed record LoadedSeries(
    ExperimentConfig Config,
    IReadOnlyDictionary<string, IReadOnlyList<JsonObject>> Instances,
    IReadOnlyDictionary<string, PromptTemplates> Prompts);

// step 1 of runner.md section 5: every error is collected, nothing is run or written; paths start at the root
public sealed class SeriesLoader(SchemaValidator schemas, string root)
{
    static readonly string[] TaskOrder = [TaskFamilies.Sort, TaskFamilies.Hanoi, TaskFamilies.Search];

    public List<string> Errors { get; } = [];

    public List<string> Warnings { get; } = [];

    // null when there is any error
    public LoadedSeries? Load(string configPath)
    {
        var name = Path.GetFileName(configPath);
        if (ContractFile.ReadText(configPath, name, Errors) is not { } text ||
            ContractFile.ParseObject(text, name, Errors) is not { } json)
        {
            return null;
        }

        Errors.AddRange(schemas.Errors(json, "experiment-config").Select(e => $"{name}: {e}"));
        if (Errors.Count > 0)
        {
            return null;
        }

        var config = ExperimentConfig.FromJson(json);
        CheckConfig(config, name);
        var instances = ReadInstances(config);
        var prompts = ReadPrompts(config);
        return Errors.Count > 0 ? null : new LoadedSeries(config, instances, prompts);
    }

    void CheckConfig(ExperimentConfig config, string name)
    {
        if (name != config.SeriesId + ".json")
        {
            Errors.Add($"{name}: the file name must be series_id: {config.SeriesId}.json");
        }

        Repeated(config.Models.Select(m => m.ModelKey), "/models: model_key");
        Repeated(config.Tasks.Select(t => t.Task), "/tasks: task");
        foreach (var task in config.Tasks)
        {
            Repeated(task.Sizes.Select(s => s.N.ToString()), $"/tasks ({task.Task}): n");
            CheckTools(config, task);
        }

        foreach (var (model, i) in config.Models.Select((m, i) => (m, i)))
        {
            if (model.Api.ApiKeyEnv is null && model.Provider is not ("ollama" or "openai_compatible"))
            {
                Errors.Add($"/models/{i}/api/api_key_env: {model.Provider} needs the name of a variable with the key");
            }

            if (model.Local is null && model.Provider == "ollama")
            {
                Errors.Add($"/models/{i}/local: ollama needs the local server and model build");
            }

            if (config.Budget is { } budget && ExperimentConfig.PriceOf(model) is { } price && price.Currency != budget.Currency)
            {
                Errors.Add($"/models/{i}/price/currency: {price.Currency} differs from the budget in {budget.Currency}");
            }

            if (model.Settings.MaxOutputTokens != config.Limits.MaxOutputTokensPerTurn)
            {
                Warnings.Add($"/models/{i}/settings/max_output_tokens: {model.Settings.MaxOutputTokens} is sent, but run_start " +
                             $"records limits.max_output_tokens_per_turn = {config.Limits.MaxOutputTokensPerTurn}");
            }
        }

        if (config.Budget is not null && config.Limits.MaxCostPerRun is null)
        {
            Errors.Add("/limits/max_cost_per_run: a budget needs the highest cost of one run");
        }
    }

    void CheckTools(ExperimentConfig config, TaskEntry task)
    {
        if (!task.ToolSet.StartsWith(task.Task + "-", StringComparison.Ordinal))
        {
            Errors.Add($"/tasks ({task.Task}): tool_set {task.ToolSet} belongs to another task");
            return;
        }

        try
        {
            _ = ToolSet.For(task.ToolSet, config.Prompt.Variant);
        }
        catch (ArgumentException e)
        {
            Errors.Add($"/tasks ({task.Task}): {e.Message}");
        }
    }

    Dictionary<string, IReadOnlyList<JsonObject>> ReadInstances(ExperimentConfig config)
    {
        var files = new Dictionary<string, IReadOnlyList<JsonObject>>(StringComparer.Ordinal);
        var byTask = new Dictionary<string, IReadOnlyList<JsonObject>>(StringComparer.Ordinal);
        foreach (var task in config.Tasks)
        {
            if (!files.TryGetValue(task.InstancesFile, out var rows))
            {
                files[task.InstancesFile] = rows = ReadInstanceFile(task.InstancesFile, config.Series);
            }

            byTask[task.Task] = rows;
            var ofTask = rows.Where(r => (string?)r["task"] == task.Task).ToList();
            foreach (var size in rows.Count == 0 ? [] : task.Sizes)
            {
                var selected = ofTask.Where(r => ExperimentConfig.Int(r["n"]) == size.N).ToList();
                if (selected.Count == 0)
                {
                    Errors.Add($"{task.InstancesFile}: no instance of {task.Task} with n = {size.N}");
                }

                Errors.AddRange(selected.Where(r => config.Faults is not null && r["fault_schedule"] is null)
                    .Select(r => $"{task.InstancesFile}: {r["instance_id"]} has no fault_schedule for the condition faults"));
            }
        }

        return byTask;
    }

    List<JsonObject> ReadInstanceFile(string file, string series)
    {
        var rows = new List<JsonObject>();
        if (Resolve(file) is not { } path || ContractFile.ReadText(path, file, Errors) is not { } text)
        {
            return rows;
        }

        var before = Errors.Count;
        var lines = text.Split('\n');
        var count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        for (var i = 0; i < count; i++)
        {
            var label = $"{file} line {i + 1}";
            if (ContractFile.ParseObject(lines[i], label, Errors) is { } row)
            {
                Errors.AddRange(schemas.Errors(row, "instance").Select(e => $"{label}: {e}"));
                rows.Add(row);
            }
        }

        if (Errors.Count > before)
        {
            return [];
        }

        if (rows.Count == 0)
        {
            Errors.Add($"{file}: no instances");
        }

        CheckInstances(file, series, rows);
        return rows;
    }

    void CheckInstances(string file, string series, List<JsonObject> rows)
    {
        Repeated(rows.Select(r => (string)r["instance_id"]!), $"{file}: instance_id");
        (int Task, int N, int Rep) last = (-1, 0, 0);
        foreach (var (row, i) in rows.Select((r, i) => (r, i)))
        {
            var id = (string)row["instance_id"]!;
            var n = ExperimentConfig.Int(row["n"]);
            var key = (Array.IndexOf(TaskOrder, (string)row["task"]!), n, ExperimentConfig.Int(row["rep"]));
            if (ExperimentConfig.Int(row["idx"]) != i)
            {
                Errors.Add($"{file}: {id} has idx {row["idx"]}, its line number from 0 is {i}");
            }

            if ((string?)row["series"] != series)
            {
                Errors.Add($"{file}: {id} belongs to the series {row["series"]}, the configuration to {series}");
            }

            if (key.CompareTo(last) < 0)
            {
                Errors.Add($"{file}: {id} breaks the order task, n, rep");
            }

            if (Size(row["initial_state"]!) != n)
            {
                Errors.Add($"{file}: {id} has a state of another size than n");
            }

            if (row["checks"]?["failed"] is JsonArray { Count: > 0 } failed)
            {
                Errors.Add($"{file}: {id} failed the checks {string.Join(", ", failed.Select(f => (string?)f))}");
            }

            last = key;
        }
    }

    static int Size(JsonNode state) => state["array"] is JsonArray array
        ? array.Count
        : state["pegs"]!.AsArray().Sum(p => p!.AsArray().Count);

    Dictionary<string, PromptTemplates> ReadPrompts(ExperimentConfig config)
    {
        var prompt = config.Prompt;
        var system = ReadPrompt(prompt.SystemFile);
        var reminder = ReadPrompt(prompt.ReminderFile);
        var byTask = new Dictionary<string, PromptTemplates>(StringComparer.Ordinal);
        foreach (var task in config.Tasks.Select(t => t.Task).Distinct())
        {
            if (!prompt.TaskFiles.TryGetValue(task, out var file))
            {
                Errors.Add($"/prompt/task_files: no text for {task}");
                continue;
            }

            byTask[task] = new PromptTemplates(prompt.PromptId, prompt.Variant, prompt.Language, prompt.AnnouncementRequested,
                system, ReadPrompt(file), reminder);
        }

        return byTask;
    }

    string ReadPrompt(string file) => Resolve(file) is { } path && ContractFile.ReadText(path, file, Errors) is { } text
        ? PromptText.FromFile(text)
        : "";

    string? Resolve(string relative)
    {
        if (relative.Split('/').Contains(".."))
        {
            Errors.Add($"{relative}: a path must stay inside the repository");
            return null;
        }

        return Path.Combine(root, relative);
    }

    void Repeated(IEnumerable<string> values, string what) => Errors.AddRange(
        values.GroupBy(v => v, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{what} {g.Key} is repeated"));
}
