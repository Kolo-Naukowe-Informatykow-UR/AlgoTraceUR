using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.Adapters;

public enum FailureKind
{
    Retry,
    Fatal,
    DailyLimit,
    ContextExceeded,
    ProviderFunds,
}

// one failed attempt: status null for a timeout or a network error
public sealed record FailedAttempt(int? Status, string ErrorType, FailureKind Kind, TimeSpan? RetryAfter);

// which failures are retried, how long to wait, and the markers of the daily limit, the context and the funds
// (protocol run-settings.md section 6, adapters.md section 6)
public static partial class RetryRules
{
    public static TimeSpan DailyLimitRetryAfter { get; } = TimeSpan.FromSeconds(600);

    static readonly int[] Retryable = [408, 409, 429, 500, 502, 503, 504, 529];

    // one table for the messages of the providers; an unknown 400 is a plain api_error
    static readonly string[] DailyMarkers = ["per day", "perday", "daily"];
    static readonly string[] ContextMarkers =
    [
        "prompt is too long", "context_length_exceeded", "input token count", "too large for model",
        "maximum context length",
    ];
    static readonly string[] FundsMarkers =
    [
        "insufficient_quota", "credit balance", "usage limits", "spend limit", "spending limit",
    ];

    public static FailedAttempt Timeout() => new(null, "timeout", FailureKind.Retry, null);

    public static FailedAttempt Network() => new(null, "network_error", FailureKind.Retry, null);

    public static FailedAttempt Classify(int status, string? body, IReadOnlyDictionary<string, string> headers, DateTimeOffset now)
    {
        var text = body ?? "";
        var retryAfter = RetryAfter(headers, now) ?? RetryDelay(text);
        var errorType = ErrorType(text) ?? $"http_{status}";
        if (status == 402)
        {
            return new(status, errorType, FailureKind.ProviderFunds, null);
        }

        if (status == 429 && (retryAfter > DailyLimitRetryAfter || Daily(text)))
        {
            return new(status, AdapterErrorKinds.DailyLimit, FailureKind.DailyLimit, retryAfter);
        }

        if (status is 400 or 429 && Has(text, FundsMarkers))
        {
            return new(status, errorType, FailureKind.ProviderFunds, null);
        }

        if (status == 400 && Has(text, ContextMarkers))
        {
            return new(status, errorType, FailureKind.ContextExceeded, null);
        }

        return Retryable.Contains(status)
            ? new(status, errorType, FailureKind.Retry, retryAfter)
            : new(status, errorType, FailureKind.Fatal, null);
    }

    // backoff_k = min(max_backoff_s, initial_backoff_s * 2^(k-1)) * (1 + 0.25 * u), u from [0, 1)
    public static TimeSpan Backoff(int failedAttempt, AdapterRetryOptions options, double u) =>
        TimeSpan.FromSeconds(Math.Min(options.MaxBackoffS, options.InitialBackoffS * Math.Pow(2, failedAttempt - 1)) * (1 + 0.25 * u));

    public static TimeSpan Wait(int failedAttempt, TimeSpan? retryAfter, AdapterRetryOptions options, double u)
    {
        var backoff = Backoff(failedAttempt, options, u);
        return retryAfter is { } after && after > backoff ? after : backoff;
    }

    // seconds or an http date
    public static TimeSpan? RetryAfter(IReadOnlyDictionary<string, string> headers, DateTimeOffset now)
    {
        if (!headers.TryGetValue("retry-after", out var value))
        {
            return null;
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return TimeSpan.FromSeconds(Math.Max(0, seconds));
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date > now ? date - now : TimeSpan.Zero
            : null;
    }

    // gemini puts the wait into the body: "retryDelay": "32s"
    public static TimeSpan? RetryDelay(string body)
    {
        var match = RetryDelayPattern().Match(body);
        return match.Success
            ? TimeSpan.FromSeconds(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;
    }

    // error.type, then error.code and error.status when they are text (gemini's code is the http number)
    public static string? ErrorType(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "type", "code", "status" })
            {
                if (error.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                    value.GetString() is { Length: > 0 } text)
                {
                    return text;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool Daily(string text) => Has(text, DailyMarkers) || DailyAbbreviation().IsMatch(text);

    static bool Has(string text, string[] markers) =>
        markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("""\b(RPD|TPD)\b""")]
    private static partial Regex DailyAbbreviation();

    [GeneratedRegex("""retryDelay\\?"?\s*:\s*\\?"(\d+(?:\.\d+)?)s""")]
    private static partial Regex RetryDelayPattern();
}
