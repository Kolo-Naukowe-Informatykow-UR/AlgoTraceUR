using System.Globalization;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Adapters;

// one entry of models[] in experiment-config.v2, as the adapters need it
public sealed record ModelEntry(
    string ModelKey,
    string Provider,
    string Model,
    string ModelVersion,
    ApiSettings Api,
    GenerationSettings Settings,
    ModelTimeouts Timeouts,
    LocalModel? Local,
    JsonObject? Price)
{
    public static ModelEntry FromJson(JsonObject entry)
    {
        var api = entry["api"]!.AsObject();
        var settings = entry["settings"]!.AsObject();
        var reasoning = settings["reasoning"]!.AsObject();
        var timeouts = entry["timeouts"]!.AsObject();
        var local = entry["local"] as JsonObject;
        return new ModelEntry(
            Text(entry["model_key"])!,
            Text(entry["provider"])!,
            Text(entry["model"])!,
            Text(entry["model_version"])!,
            new ApiSettings(Text(api["base_url"]), Text(api["api_version"]), Text(api["api_key_env"])),
            new GenerationSettings(
                Number(settings["temperature"]),
                Number(settings["top_p"]),
                (long?)Number(settings["seed"]),
                (int)Number(settings["max_output_tokens"])!,
                new ReasoningSettings(
                    Text(reasoning["mode"])!,
                    Text(reasoning["effort"]),
                    (int?)Number(reasoning["budget_tokens"])),
                Text(settings["tool_choice"])!,
                settings["parallel_tool_calls"]!.GetValue<bool>(),
                settings["strict_tools"]!.GetValue<bool>(),
                (settings["provider_options"] as JsonObject)?.DeepClone().AsObject() ?? []),
            new ModelTimeouts(Number(timeouts["request_timeout_s"])!.Value, Number(timeouts["run_timeout_s"])!.Value),
            local is null
                ? null
                : new LocalModel(
                    Text(local["server"])!,
                    Text(local["server_version"])!,
                    (int)Number(local["context_length"])!,
                    Text(local["quantization"])),
            entry["price"]?.DeepClone() as JsonObject);
    }

    static string? Text(JsonNode? node) => node?.GetValue<string>();

    // works for parsed and code-built nodes alike
    static double? Number(JsonNode? node) =>
        node is null ? null : double.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
}

public sealed record ApiSettings(string? BaseUrl, string? ApiVersion, string? ApiKeyEnv);

public sealed record ReasoningSettings(string Mode, string? Effort, int? BudgetTokens)
{
    public static ReasoningSettings None { get; } = new("none", null, null);
}

public sealed record GenerationSettings(
    double? Temperature,
    double? TopP,
    long? Seed,
    int MaxOutputTokens,
    ReasoningSettings Reasoning,
    string ToolChoice,
    bool ParallelToolCalls,
    bool StrictTools,
    JsonObject ProviderOptions);

public sealed record ModelTimeouts(double RequestTimeoutS, double RunTimeoutS);

public sealed record LocalModel(string Server, string ServerVersion, int ContextLength, string? Quantization);
