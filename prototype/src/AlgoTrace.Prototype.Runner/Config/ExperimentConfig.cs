using System.Globalization;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// experiment-config.v2 as the runner uses it, read only after the schema accepted the file
public sealed record ExperimentConfig(
    string Sha256,
    string Series,
    string SeriesId,
    string Condition,
    int Repetitions,
    IReadOnlyList<ModelEntry> Models,
    IReadOnlyList<TaskEntry> Tasks,
    PromptEntry Prompt,
    SeriesLimits Limits,
    FaultRule? Faults,
    RetrySettings Retries,
    Cost? Budget,
    OutputPaths Output)
{
    public static ExperimentConfig FromJson(JsonObject json)
    {
        var prompt = json["prompt"]!;
        var limits = json["limits"]!;
        var retries = json["retries"]!;
        var output = json["output"]!;
        return new ExperimentConfig(
            RunIds.ConfigSha256(json),
            Text(json["series"]),
            Text(json["series_id"]),
            Text(json["condition"]),
            Int(json["repetitions"]),
            [.. json["models"]!.AsArray().Select(m => ModelEntry.FromJson(m!.AsObject()))],
            [.. json["tasks"]!.AsArray().Select(t => new TaskEntry(
                Text(t!["task"]),
                Text(t["tool_set"]),
                (string?)t["compare_result_format"],
                Text(t["instances_file"]),
                [.. t["sizes"]!.AsArray().Select(s => new SizeEntry(Int(s!["n"]), Int(s["max_steps"])))]))],
            new PromptEntry(
                Text(prompt["prompt_id"]),
                Text(prompt["prompt_variant"]),
                Text(prompt["language"]),
                prompt["announcement_requested"]!.GetValue<bool>(),
                Text(prompt["system_file"]),
                prompt["task_files"]!.AsObject().ToDictionary(f => f.Key, f => Text(f.Value), StringComparer.Ordinal),
                Text(prompt["reminder_file"])),
            new SeriesLimits(
                Int(limits["max_errors"]),
                Int(limits["max_reminders"]),
                Int(limits["max_output_tokens_per_turn"]),
                limits["max_cost_per_run"] is { } cost ? Decimal(cost) : null),
            json["faults"] is JsonObject faults
                ? new FaultRule(Text(faults["fault_type"]), Int(faults["fault_length"]), Text(faults["message"]))
                : null,
            new RetrySettings(
                new AdapterRetryOptions(
                    Int(retries["max_api_retries"]),
                    (double)Decimal(retries["initial_backoff_s"]),
                    (double)Decimal(retries["max_backoff_s"])),
                Int(retries["max_run_retries"])),
            json["budget"] is JsonObject budget ? new Cost(Decimal(budget["amount"]), Text(budget["currency"])) : null,
            new OutputPaths(Text(output["runs_dir"]), Text(output["results_csv"]), output["save_raw"]!.GetValue<bool>()));
    }

    public static Price? PriceOf(ModelEntry model) => model.Price is not { } price
        ? null
        : new Price(
            Text(price["currency"]),
            Decimal(price["input_per_mtok"]),
            Decimal(price["cached_input_per_mtok"]),
            Decimal(price["cache_write_per_mtok"]),
            Decimal(price["output_per_mtok"]),
            Text(price["valid_from"]),
            Text(price["source"]));

    // the schema takes 5.0 as an integer too
    public static int Int(JsonNode? node) => (int)Decimal(node);

    public static decimal Decimal(JsonNode? node) =>
        decimal.Parse(node!.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    static string Text(JsonNode? node) => node!.GetValue<string>();
}

public sealed record TaskEntry(
    string Task, string ToolSet, string? CompareResultFormat, string InstancesFile, IReadOnlyList<SizeEntry> Sizes);

public sealed record SizeEntry(int N, int MaxSteps);

public sealed record PromptEntry(
    string PromptId,
    string Variant,
    string Language,
    bool AnnouncementRequested,
    string SystemFile,
    IReadOnlyDictionary<string, string> TaskFiles,
    string ReminderFile);

public sealed record SeriesLimits(int MaxErrors, int MaxReminders, int MaxOutputTokensPerTurn, decimal? MaxCostPerRun);

public sealed record FaultRule(string FaultType, int FaultLength, string Message);

public sealed record RetrySettings(AdapterRetryOptions Api, int MaxRunRetries);

public sealed record OutputPaths(string RunsDir, string ResultsCsv, bool SaveRaw);
