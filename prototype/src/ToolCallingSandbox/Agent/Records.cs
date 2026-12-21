using ToolCallingSandbox.Models;

namespace ToolCallingSandbox.Agent;

// limits of every run of a plan
public sealed record RunLimits(
    int CallTimeoutMs = 2000,
    int FaultDelayMs = 3000,
    int ActiveRunMinutes = 15,
    int WallRunMinutes = 120,
    int MaxConsecutiveErrors = 5,
    int ProviderRepeats = 1);

// one cell of an experiment on one instance
public sealed record RunSpec(
    string RunId,
    string Experiment,
    string ModelKey,
    string ModelId,
    string Family,
    int Size,
    int Repetition,
    double FaultRate,
    string InstanceId);

public static class CallOutcomes
{
    public const string Ok = "ok";
    public const string ValidationError = "validation_error";
    public const string BindingError = "binding_error";
    public const string UnknownFunction = "unknown_function";
    public const string InjectedFault = "injected_fault";
    public const string InjectedTimeout = "injected_timeout";
    public const string NotExecuted = "not_executed";

    public static IReadOnlyList<string> Errors { get; } = [ValidationError, BindingError, UnknownFunction, InjectedFault, InjectedTimeout];
}

public static class EndReasons
{
    public const string Finished = "finished";
    public const string Answered = "answered";
    public const string TextAnswer = "text_answer";
    public const string CallBudget = "call_budget";
    public const string RoundLimit = "round_limit";
    public const string ConsecutiveErrors = "consecutive_errors";
    public const string RunTimeout = "run_timeout";
    public const string ProviderError = "provider_error";
}

// one function call the model returned, in the order of rounds and positions
public sealed record ToolCallRecord(
    int Index,
    int Round,
    int Position,
    string Name,
    string Arguments,
    string Outcome,
    string? ErrorCategory,
    string? Result,
    bool StateChanged,
    double DurationMs);

// everything one run produced; the report reads only these files
public sealed record RunRecord(
    RunSpec Spec,
    DateTimeOffset StartedAt,
    string? ReportedModelVersion,
    bool Success,
    string EndReason,
    bool FinalToolCalled,
    string FinalState,
    int Calls,
    int ValidationErrors,
    IReadOnlyDictionary<string, int> ValidationErrorsByCategory,
    int BindingErrors,
    int UnknownFunctions,
    int InjectedFaults,
    int InjectedTimeouts,
    int NotExecuted,
    int ErrorEvents,
    int RecoveredErrors,
    int? Compares,
    int Requests,
    int Attempts,
    long InputTokens,
    long OutputTokens,
    long ReasoningTokens,
    long CachedInputTokens,
    double WallTimeSeconds,
    double ActiveTimeSeconds,
    double ModelTimeSeconds,
    double MedianRequestMs,
    int ReferenceCalls,
    int? LowerBoundCompares,
    int CallBudget,
    string? FinalText,
    string? Error,
    IReadOnlyList<ModelRequestRecord> RequestLog,
    IReadOnlyList<ToolCallRecord> CallLog)
{
    public string Summary() =>
        $"{Spec.RunId}: {(Success ? "success" : "failure")} {EndReason}, calls {Calls} (ref {ReferenceCalls}, budget {CallBudget}), " +
        $"errors {ErrorEvents} (recovered {RecoveredErrors}), requests {Requests}, attempts {Attempts}, " +
        $"tokens {InputTokens}/{OutputTokens}, {WallTimeSeconds:F1} s" + (Error is null ? "" : $", error: {Error}");
}
