using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// one line of the run log per event, flushed at once
public interface IRunEventSink
{
    void Write(JsonObject runEvent);
}

// the budget guard of the series, asked after every turn (run-settings.md section 7)
public interface ICostGuard
{
    bool StopAfterTurn(decimal runCostSoFar);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public sealed class NoCostGuard : ICostGuard
{
    public static NoCostGuard Instance { get; } = new();

    public bool StopAfterTurn(decimal runCostSoFar) => false;
}

// keys of the IChatClient contract with the adapters (environment.md section 4)
public static class ChatKeys
{
    public const string ArgumentsRaw = "algotrace.arguments_raw";
    public const string FinishReasonRaw = "algotrace.finish_reason_raw";
    public const string SystemFingerprint = "algotrace.system_fingerprint";
    public const string CacheWrite = "algotrace.cache_write";
    public const string LatencyMs = "algotrace.latency_ms";
    public const string Attempts = "algotrace.attempts";
    public const string Retries = "algotrace.retries";
    public const string RawRef = "algotrace.raw_ref";
    public const string IsError = "algotrace.is_error";
    public const string StrictTools = "algotrace.strict_tools";
    public const string ErrorKind = "algotrace.error_kind";
    public const string ErrorType = "algotrace.error_type";
    public const string ErrorMessage = "algotrace.error_message";
}

// values of algotrace.error_kind
public static class ErrorKinds
{
    public const string ApiError = "api_error";
    public const string DailyLimit = "daily_limit";
    public const string ContextExceeded = "context_exceeded";
    public const string ProviderFunds = "provider_funds";
}

public static class EndReasons
{
    public const string DoneSolved = "done_solved";
    public const string DoneUnsolved = "done_unsolved";
    public const string StepLimit = "step_limit";
    public const string TooManyErrors = "too_many_errors";
    public const string NoToolCall = "no_tool_call";
    public const string ContextExceeded = "context_exceeded";
    public const string TimeLimit = "time_limit";
    public const string CostLimit = "cost_limit";
    public const string ApiError = "api_error";
    public const string Interrupted = "interrupted";
}
