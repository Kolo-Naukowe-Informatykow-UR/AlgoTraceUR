namespace AlgoTrace.Prototype.Adapters;

// what one run gives its adapter: raw_ref needs the run id, the seed of ollama is the seed of the instance
public sealed record AdapterRunContext(string RunId, string? RawLogPath, long? Seed);

// own retry loop of the adapters (protocol run-settings.md section 6); the sdk retries are off
public sealed record AdapterRetryOptions(int MaxApiRetries, double InitialBackoffS, double MaxBackoffS)
{
    public static AdapterRetryOptions Protocol { get; } = new(5, 2.0, 120.0);
}

// software.local_server of run_start plus the digest of the model, to compare with model_version
public sealed record LocalServerInfo(string Server, string ServerVersion, int ContextLength, string? Quantization, string? Digest);

// seams for tests: fake http, environment variables, recorded waits instead of sleeping, no jitter
public sealed class AdapterHooks
{
    public HttpMessageHandler? InnerHandler { get; init; }
    public Func<string, string?>? GetEnv { get; init; }
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; init; }
    public Func<double>? Jitter { get; init; }
    public TimeProvider? Time { get; init; }
}

// keys of the IChatClient contract with the environment (adapters.md section 4.1); the same values as its ChatKeys
public static class AdapterKeys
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

// algotrace.error_kind values
public static class AdapterErrorKinds
{
    public const string ApiError = "api_error";
    public const string DailyLimit = "daily_limit";
    public const string ContextExceeded = "context_exceeded";
    public const string ProviderFunds = "provider_funds";
}
