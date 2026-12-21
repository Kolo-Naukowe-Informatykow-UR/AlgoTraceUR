using System.Globalization;
using System.Text.RegularExpressions;

namespace ToolCallingSandbox.Models;

// the provider failed for good: retries used up or an error that a retry cannot fix
public sealed class ProviderException(string message) : Exception(message);

// the daily request quota of the model is used up; the experiment stops and resumes another day
public sealed class QuotaExhaustedException(string quotaId, string message) : Exception(message)
{
    public string QuotaId { get; } = quotaId;
}

// one failed attempt as the request layer sees it
public sealed record AttemptFailure(string Outcome, bool Retryable, bool DailyQuota, TimeSpan? RetryDelay, string? QuotaId, string Message);

public static partial class RetryPolicy
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    // outcome names: 429, 5xx, timeout, network, or the http status of an error that is not retried
    public static AttemptFailure Classify(Exception exception)
    {
        switch (exception)
        {
            case OperationCanceledException or TimeoutException:
                return new("timeout", true, false, null, null, "attempt timed out");
            case Google.GenAI.ApiException api:
            {
                var status = api.StatusCode != 0 ? api.StatusCode : GuessStatus(api.Message);
                var message = $"{status} {api.Status}: {api.Message}";
                if (status == 429)
                {
                    var quotaIds = QuotaIdPattern().Matches(api.Message).Select(match => match.Groups[1].Value).Distinct().ToList();
                    var daily = quotaIds.FirstOrDefault(id => id.Contains("PerDay", StringComparison.Ordinal));
                    return new("429", daily is null, daily is not null, ParseRetryDelay(api.Message), daily ?? quotaIds.FirstOrDefault(), message);
                }

                return status is 500 or 502 or 503 or 504
                    ? new("5xx", true, false, null, null, message)
                    : new(status.ToString(CultureInfo.InvariantCulture), false, false, null, null, message);
            }
            case HttpRequestException or IOException:
                return new("network", true, false, null, null, $"{exception.GetType().Name}: {exception.Message}");
            default:
                return new("error", false, false, null, null, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    // max(retryDelay, min(2^n s + U(0, 1) s, 60 s)) after the n-th failed attempt
    public static TimeSpan Backoff(int failedAttempt, TimeSpan? retryDelay, Random random)
    {
        var exponential = TimeSpan.FromSeconds(Math.Pow(2, failedAttempt) + random.NextDouble());
        var capped = exponential < MaxBackoff ? exponential : MaxBackoff;
        return retryDelay is { } delay && delay > capped ? delay : capped;
    }

    public static TimeSpan? ParseRetryDelay(string text)
    {
        var match = RetryDelayPattern().Match(text);
        return match.Success ? TimeSpan.FromSeconds(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
    }

    // some sdk errors carry no status code, only the error body
    private static int GuessStatus(string message) =>
        message.Contains("RESOURCE_EXHAUSTED", StringComparison.Ordinal) ? 429
        : message.Contains("UNAVAILABLE", StringComparison.Ordinal) ? 503
        : message.Contains("INTERNAL", StringComparison.Ordinal) ? 500
        : 0;

    [GeneratedRegex("""quotaId\\?"?\s*[:=]\s*\\?"?([A-Za-z0-9_\-]+)""")]
    private static partial Regex QuotaIdPattern();

    [GeneratedRegex("""retryDelay\\?"?\s*[:=]\s*\\?"?(\d+(?:\.\d+)?)s""")]
    private static partial Regex RetryDelayPattern();
}
