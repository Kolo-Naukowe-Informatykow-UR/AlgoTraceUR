namespace AlgoTrace.Prototype.Adapters.Tests;

// the retry rules without http: what is retried, what stops at once and how long to wait
public sealed class RetryRulesTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    static readonly Dictionary<string, string> NoHeaders = [];

    [Theory]
    [InlineData(408)]
    [InlineData(409)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    [InlineData(529)]
    public void Transient_statuses_are_retried(int status) =>
        Assert.Equal(FailureKind.Retry, RetryRules.Classify(status, "{}", NoHeaders, Now).Kind);

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(422)]
    public void Other_statuses_stop_at_once(int status) =>
        Assert.Equal(FailureKind.Fatal, RetryRules.Classify(status, "{}", NoHeaders, Now).Kind);

    [Theory]
    [InlineData(402, """{"error":{"message":"Payment required"}}""")]
    [InlineData(429, """{"error":{"type":"insufficient_quota","message":"You exceeded your current quota"}}""")]
    [InlineData(400, """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the API."}}""")]
    public void Exhausted_funds_are_provider_funds(int status, string body) =>
        Assert.Equal(FailureKind.ProviderFunds, RetryRules.Classify(status, body, NoHeaders, Now).Kind);

    [Theory]
    [InlineData("""{"error":{"message":"Rate limit reached for model on tokens per day (TPD): Limit 500000"}}""")]
    [InlineData("""{"error":{"message":"Quota exceeded, quotaId: GenerateRequestsPerDayPerProjectPerModel-FreeTier"}}""")]
    [InlineData("""{"error":{"message":"daily limit reached"}}""")]
    public void Daily_markers_make_a_429_a_daily_limit(string body)
    {
        var failure = RetryRules.Classify(429, body, NoHeaders, Now);

        Assert.Equal(FailureKind.DailyLimit, failure.Kind);
        Assert.Equal(AdapterErrorKinds.DailyLimit, failure.ErrorType);
    }

    [Fact]
    public void A_retry_after_over_ten_minutes_is_a_daily_limit()
    {
        Assert.Equal(FailureKind.DailyLimit, RetryRules.Classify(429, "{}", new Dictionary<string, string> { ["retry-after"] = "601" }, Now).Kind);
        Assert.Equal(FailureKind.Retry, RetryRules.Classify(429, "{}", new Dictionary<string, string> { ["retry-after"] = "600" }, Now).Kind);
    }

    // the free tier of gemini mentions billing in every 429; that is no lack of funds
    [Fact]
    public void Billing_in_a_429_text_is_not_a_lack_of_funds()
    {
        const string Body = """{"error":{"code":429,"message":"You exceeded your current quota, please check your plan and billing details.","status":"RESOURCE_EXHAUSTED"}}""";

        Assert.Equal(FailureKind.Retry, RetryRules.Classify(429, Body, NoHeaders, Now).Kind);
    }

    [Theory]
    [InlineData("""{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 250000 tokens > 200000 maximum"}}""", "invalid_request_error")]
    [InlineData("""{"error":{"code":"context_length_exceeded","message":"Your input exceeds the context window of this model."}}""", "context_length_exceeded")]
    public void Too_long_input_is_context_exceeded(string body, string errorType)
    {
        var failure = RetryRules.Classify(400, body, NoHeaders, Now);

        Assert.Equal(FailureKind.ContextExceeded, failure.Kind);
        Assert.Equal(errorType, failure.ErrorType);
    }

    [Fact]
    public void Error_type_falls_back_to_the_status()
    {
        Assert.Equal("overloaded_error", RetryRules.Classify(529, """{"type":"error","error":{"type":"overloaded_error"}}""", NoHeaders, Now).ErrorType);
        Assert.Equal("http_502", RetryRules.Classify(502, "<html>bad gateway</html>", NoHeaders, Now).ErrorType);
    }

    [Fact]
    public void Backoff_grows_and_is_capped()
    {
        var options = AdapterRetryOptions.Protocol;

        Assert.Equal([2.0, 4, 8, 16, 32, 64, 120, 120], Enumerable.Range(1, 8).Select(k => RetryRules.Backoff(k, options, 0).TotalSeconds));
        Assert.Equal(2.5, RetryRules.Backoff(1, options, 1).TotalSeconds);
        Assert.Equal(150, RetryRules.Backoff(9, options, 1).TotalSeconds);
    }

    [Fact]
    public void Wait_is_the_longer_of_retry_after_and_backoff()
    {
        var options = AdapterRetryOptions.Protocol;

        Assert.Equal(TimeSpan.FromSeconds(30), RetryRules.Wait(1, TimeSpan.FromSeconds(30), options, 0));
        Assert.Equal(TimeSpan.FromSeconds(8), RetryRules.Wait(3, TimeSpan.FromSeconds(1), options, 0));
        Assert.Equal(TimeSpan.FromSeconds(4), RetryRules.Wait(2, null, options, 0));
    }

    [Fact]
    public void Retry_after_reads_seconds_and_http_dates()
    {
        Assert.Equal(TimeSpan.FromSeconds(12), RetryRules.RetryAfter(new Dictionary<string, string> { ["retry-after"] = "12" }, Now));
        Assert.Equal(TimeSpan.FromSeconds(90),
            RetryRules.RetryAfter(new Dictionary<string, string> { ["retry-after"] = "Tue, 01 Dec 2026 12:01:30 GMT" }, Now));
        Assert.Equal(TimeSpan.Zero,
            RetryRules.RetryAfter(new Dictionary<string, string> { ["retry-after"] = "Tue, 01 Dec 2026 11:00:00 GMT" }, Now));
        Assert.Null(RetryRules.RetryAfter(NoHeaders, Now));
    }

    [Theory]
    [InlineData("""{"error":{"details":[{"retryDelay":"32s"}]}}""", 32.0)]
    [InlineData("""{"error":{"details":[{"retryDelay": "1.5s"}]}}""", 1.5)]
    [InlineData("""{"message":"{\"error\":{\"details\":[{\"retryDelay\":\"12s\"}]}}"}""", 12.0)]
    public void Retry_delay_comes_from_the_gemini_body(string body, double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetryRules.RetryDelay(body));
}
