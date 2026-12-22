using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Runner;

// rows of results-row.v2, derived only from run logs
public static class ResultsWriter
{
    // the same fields as derive_row in schemas/check_examples.py
    public static JsonObject Derive(RunLog log)
    {
        var start = log.Start;
        var end = log.End ?? throw new ArgumentException("a row needs a finished run", nameof(log));
        var prompt = start["prompt"]!;
        var counts = end["counts"]!;
        var tools = counts["executed_by_tool"]!.AsObject();
        var usage = end["usage_total"]!;
        var faults = start["faults"];
        return new JsonObject
        {
            ["schema_version"] = Copy(start["schema_version"]),
            ["series_id"] = Copy(start["series_id"]),
            ["series"] = Copy(start["series"]),
            ["run_id"] = Copy(start["run_id"]),
            ["condition"] = Copy(start["condition"]),
            ["fault_type"] = Copy(faults?["fault_type"]),
            ["model_key"] = Copy(start["model_key"]),
            ["provider"] = Copy(start["provider"]),
            ["model_requested"] = Copy(start["model_requested"]),
            ["model_version"] = Copy(start["model_version"]),
            ["model_returned"] = log.ModelReturned,
            ["task"] = Copy(start["task"]),
            ["n"] = Copy(start["n"]),
            ["instance_id"] = Copy(start["instance_id"]),
            ["repetition"] = Copy(start["repetition"]),
            ["run_attempt"] = Copy(start["run_attempt"]),
            ["prompt_id"] = Copy(prompt["prompt_id"]),
            ["prompt_variant"] = Copy(prompt["prompt_variant"]),
            ["announcement_requested"] = Copy(prompt["announcement_requested"]),
            ["tool_set"] = Copy(start["tools"]!["tool_set"]),
            ["parallel_tool_calls"] = Copy(start["parallel_tool_calls"]),
            ["strict_tools"] = Copy(start["strict_tools"]),
            ["solved"] = Copy(end["solved"]),
            ["done_called"] = Copy(end["done_called"]),
            ["end_reason"] = Copy(end["end_reason"]),
            ["superseded_by"] = Copy(end["superseded_by"]),
            ["steps"] = Copy(end["steps"]),
            ["turns"] = Copy(end["turns"]),
            ["executed_calls"] = tools.Sum(t => ExperimentConfig.Int(t.Value)),
            ["compare_calls"] = Calls("compare"),
            ["swap_calls"] = Calls("swap"),
            ["move_calls"] = Calls("move"),
            ["read_calls"] = Calls("read"),
            ["done_calls"] = Calls("done"),
            ["validation_errors"] = Copy(counts["validation_errors"]),
            ["injected_faults"] = Copy(counts["injected_faults"]),
            ["fault_fired"] = faults is null ? null : ExperimentConfig.Int(counts["injected_faults"]) > 0,
            ["skipped_calls"] = Copy(counts["skipped_calls"]),
            ["text_turns"] = Copy(counts["text_turns"]),
            ["reminders"] = Copy(counts["reminders"]),
            ["parallel_turns"] = Copy(counts["parallel_turns"]),
            ["input_tokens"] = Copy(usage["input"]),
            ["cached_input_tokens"] = Copy(usage["cached_input"]),
            ["cache_write_tokens"] = Copy(usage["cache_write"]),
            ["output_tokens"] = Copy(usage["output"]),
            ["reasoning_tokens"] = Copy(usage["reasoning"]),
            ["cost"] = Copy(end["cost"]?["amount"]),
            ["currency"] = Copy(end["cost"]?["currency"]),
            ["duration_ms"] = Copy(end["duration_ms"]),
            ["started_at"] = Copy(start["ts"]),
            ["ended_at"] = Copy(end["ts"]),
            ["env_version"] = Copy(start["env_version"]),
            ["config_sha256"] = Copy(start["config_sha256"]),
        };

        int Calls(string tool) => tools[tool] is { } count ? ExperimentConfig.Int(count) : 0;
    }

    // rfc 4180 with lf: header in the order of the schema, an empty cell is null
    public static string ToCsv(IReadOnlyList<string> columns, IEnumerable<JsonObject> rows)
    {
        var text = new StringBuilder().AppendJoin(',', columns).Append('\n');
        foreach (var row in rows)
        {
            text.AppendJoin(',', columns.Select(c => Field(row[c]))).Append('\n');
        }

        return text.ToString();
    }

    static JsonNode? Copy(JsonNode? node) => node?.DeepClone();

    // numbers keep the literal of the log
    static string Field(JsonNode? value)
    {
        var text = value is null ? "" : value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
        return text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
