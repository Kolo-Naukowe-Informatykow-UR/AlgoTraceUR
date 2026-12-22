using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// what the series gives the environment for one run; the environment adds the rest of run_start
public sealed record RunSpec(
    RunHeader Header,
    JsonObject Instance,              // one instance.v2 row
    PromptTemplates Prompt,
    string ToolSet,                   // sort-v1, hanoi-v1, search-v1
    string? CompareResultFormat,      // words, symbols, null without compare
    RunLimits Limits,
    FaultPlan? Faults,                // null in condition main
    int? ContextBudgetTokens = null,  // num_ctx - num_predict of a local model
    string? RetryRunId = null);       // run_id of attempt + 1 when the series runs it after api_error

// the fields of run_start the series knows
public sealed record RunHeader(
    string RunId,
    int RunAttempt,
    string Series,
    string SeriesId,
    string ConfigSha256,
    string Condition,
    string ModelKey,
    string Provider,
    string ModelRequested,
    string ModelVersion,               // a version or digest; the requested name when the provider gives none
    string? ApiVersion,
    JsonObject SettingsSent,
    bool ParallelToolCalls,
    bool StrictTools,
    int Repetition,
    Price? Price,
    string RunnerVersion,
    JsonObject Software);

// texts before substitution, as in the files of prompt.system_file, task_files and reminder_file
public sealed record PromptTemplates(
    string PromptId,
    string Variant,
    string Language,
    bool AnnouncementRequested,
    string System,
    string Task,
    string Reminder);

public sealed record RunLimits(
    int MaxSteps,
    int MaxErrors,
    int MaxReminders,
    int MaxOutputTokensPerTurn,
    decimal? MaxCostPerRun,
    int RequestTimeoutS,
    int RunTimeoutS)
{
    public JsonObject ToJson() => new()
    {
        ["max_steps"] = MaxSteps,
        ["max_errors"] = MaxErrors,
        ["max_reminders"] = MaxReminders,
        ["max_output_tokens_per_turn"] = MaxOutputTokensPerTurn,
        ["max_cost_per_run"] = MaxCostPerRun,
        ["request_timeout_s"] = RequestTimeoutS,
        ["run_timeout_s"] = RunTimeoutS,
    };
}

// the fault of the configuration with the schedule of the instance
public sealed record FaultPlan(string FaultType, int FaultLength, string Message, long FaultSeed, int FaultPosition)
{
    public const string OneOff = "one_off";
    public const string Persistent = "persistent";

    public JsonObject ToJson() => new()
    {
        ["fault_type"] = FaultType,
        ["fault_length"] = FaultLength,
        ["message"] = Message,
        ["fault_seed"] = FaultSeed,
        ["fault_position"] = FaultPosition,
    };
}

// price list entry: cost = ((input - cached) * input + cached * cached + cache_write * write + output * output) / 1e6
public sealed record Price(
    string Currency,
    decimal InputPerMtok,
    decimal CachedInputPerMtok,
    decimal CacheWritePerMtok,
    decimal OutputPerMtok,
    string ValidFrom,
    string Source)
{
    public Cost CostOf(TokenUsage usage)
    {
        var input = usage.Input ?? 0;
        var cached = usage.CachedInput ?? 0;
        var amount = ((input - cached) * InputPerMtok + cached * CachedInputPerMtok
            + (usage.CacheWrite ?? 0) * CacheWritePerMtok + (usage.Output ?? 0) * OutputPerMtok) / 1_000_000m;
        return new Cost(amount, Currency);
    }

    public JsonObject ToJson() => new()
    {
        ["currency"] = Currency,
        ["input_per_mtok"] = InputPerMtok,
        ["cached_input_per_mtok"] = CachedInputPerMtok,
        ["cache_write_per_mtok"] = CacheWritePerMtok,
        ["output_per_mtok"] = OutputPerMtok,
        ["valid_from"] = ValidFrom,
        ["source"] = Source,
    };
}

public sealed record Cost(decimal Amount, string Currency)
{
    public Cost Add(Cost other) => new(Amount + other.Amount, Currency);

    // trailing zeros of decimal arithmetic would show in the file
    public JsonObject ToJson() => new() { ["amount"] = Amount / 1.000000000000000000000000000000000m, ["currency"] = Currency };
}

// token counts as the provider reports them; null = not reported
public sealed record TokenUsage(long? Input, long? CachedInput, long? CacheWrite, long? Output, long? Reasoning)
{
    public static TokenUsage None { get; } = new(null, null, null, null, null);

    // sum of the reported counts; a field no turn reported stays null
    public TokenUsage Add(TokenUsage other) => new(
        Sum(Input, other.Input), Sum(CachedInput, other.CachedInput), Sum(CacheWrite, other.CacheWrite),
        Sum(Output, other.Output), Sum(Reasoning, other.Reasoning));

    public JsonObject ToJson() => new()
    {
        ["input"] = Input,
        ["cached_input"] = CachedInput,
        ["cache_write"] = CacheWrite,
        ["output"] = Output,
        ["reasoning"] = Reasoning,
    };

    private static long? Sum(long? a, long? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);
}

public sealed record RunError(string Type, string Message);

// the result for the series; ErrorKind is the algotrace.error_kind of the adapter that ended the run
public sealed record RunOutcome(
    string RunId,
    string EndReason,
    bool Solved,
    int Steps,
    int Turns,
    Cost? Cost,
    RunError? Error,
    string? ErrorKind,
    string? SupersededBy);
