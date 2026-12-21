namespace ToolCallingSandbox.Models;

public static class Providers
{
    public const string Gemini = "gemini";
    public const string Scripted = "scripted";
}

// one model of a plan; the request layer reads its pacing and retry settings
public sealed record ModelSpec(
    string Key,
    string Provider,
    string ModelId,
    string? ApiKeyVariable = null,
    int MinRequestIntervalMs = 0,
    int AttemptTimeoutMs = 60000,
    int MaxAttempts = 6,
    IReadOnlyList<string>? Scenarios = null);
