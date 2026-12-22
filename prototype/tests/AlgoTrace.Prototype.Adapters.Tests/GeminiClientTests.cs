using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using static AlgoTrace.Prototype.Adapters.Tests.AdapterFixtures;

namespace AlgoTrace.Prototype.Adapters.Tests;

// adapters.md section 8 for gcp.gen_ai on a fake http server: T3, the Gemini part of T6, T10, the key never in the
// records (as T7) and the retry rules
public sealed class GeminiClientTests : IDisposable
{
    const string Unavailable = """{"error":{"code":503,"message":"The model is overloaded. Please try again later.","status":"UNAVAILABLE"}}""";

    const string TextAnswer = """
        {"candidates":[{"content":{"role":"model","parts":[{"text":"I will use bubble sort."}]},"finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":100,"candidatesTokenCount":8,"totalTokenCount":108},
         "modelVersion":"gemini-4-hydrogen","responseId":"resp-text"}
        """;

    // T10: no id, a signature (base64, the api type is bytes), STOP with a call
    const string CallAnswer = """
        {"candidates":[{"content":{"role":"model","parts":[
           {"functionCall":{"name":"compare","args":{"j":1,"i":0}},"thoughtSignature":"dHMtMQ=="}]},
           "finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":100,"candidatesTokenCount":10,"thoughtsTokenCount":30,"totalTokenCount":140},
         "modelVersion":"gemini-4-hydrogen","responseId":"resp-call"}
        """;

    readonly MockServer _server = new();
    readonly TestHooks _hooks = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task T3_six_503_answers_give_one_error_response_with_every_attempt()
    {
        _server.Sequence(MockServer.Json(503, Unavailable));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(true, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal("error", response.FinishReason?.Value);
        Assert.Empty(response.Messages.SelectMany(m => m.Contents));
        Assert.Equal(AdapterErrorKinds.ApiError, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal("UNAVAILABLE", response.Extra(AdapterKeys.ErrorType));
        Assert.Equal(6, response.Extra(AdapterKeys.Attempts));
        Assert.Equal("6 attempts of the request for turn 1 failed with HTTP 503", response.Extra(AdapterKeys.ErrorMessage));
        var retries = response.Retries();
        Assert.Equal(6, retries.Count);
        Assert.All(retries, r =>
        {
            Assert.Equal(503, Number(r!["status"]));
            Assert.Equal("UNAVAILABLE", r["error_type"]!.GetValue<string>());
        });
        Assert.Equal([2000L, 4000, 8000, 16000, 32000, 0], retries.Select(r => Number(r!["wait_ms"])));
        Assert.Equal([2000L, 4000, 8000, 16000, 32000], _hooks.WaitsMs);
        Assert.Equal(6, _server.Requests);
    }

    [Fact]
    public async Task T6_gemini_body_has_no_strict_and_the_schema_as_given()
    {
        _server.Sequence(MockServer.Json(200, TextAnswer));
        using var client = Client();

        await client.GetResponseAsync(SortTask(), Options(true, "compare", "done"), TestContext.Current.CancellationToken);

        var body = _server.Bodies.Single();
        Assert.DoesNotContain("strict", body, StringComparison.Ordinal);
        Assert.False(client.StrictToolsSent);
        var declarations = JsonNode.Parse(body)!["tools"]![0]!["functionDeclarations"]!.AsArray();
        Assert.Equal(["compare", "done"], declarations.Select(d => d!["name"]!.GetValue<string>()));
        foreach (var name in new[] { "compare", "done" })
        {
            var input = Parameters("sort-v1", name);
            var sent = declarations.Single(d => d!["name"]!.GetValue<string>() == name)!["parametersJsonSchema"];
            Assert.True(JsonNode.DeepEquals(input, sent), $"schema of {name} changed: {sent?.ToJsonString()}");
            // character for character: the compact form of the input is a piece of the body
            Assert.Contains(input.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task T10_signature_generated_id_and_tokens_and_the_answer_sent_back()
    {
        _server.Sequence(MockServer.Json(200, CallAnswer), MockServer.Json(200, TextAnswer));
        using var client = Client();
        var history = SortTask();
        var options = Options(false, "compare", "swap", "done");

        var first = await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);

        var call = Assert.Single(first.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.Equal("""{"j":1,"i":0}""", call.Raw());
        Assert.False(string.IsNullOrEmpty(call.CallId));
        Assert.Equal("compare", call.Name);
        Assert.Equal("tool_call", first.FinishReason?.Value);
        Assert.Equal("STOP", first.Extra(AdapterKeys.FinishReasonRaw));
        Assert.Equal(100, first.Usage?.InputTokenCount);
        Assert.Equal(40, first.Usage?.OutputTokenCount);
        Assert.Equal(30, first.Usage?.ReasoningTokenCount);
        Assert.Equal("gemini-4-hydrogen", first.ModelId);
        Assert.Equal("resp-call", first.ResponseId);
        var thinking = _server.Body(0)["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>();
        Assert.Equal("low", thinking, ignoreCase: true);

        history.AddRange(first.Messages);
        history.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "less")]));
        await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);

        var contents = _server.Body(1)["contents"]!.AsArray();
        Assert.Equal(["user", "model", "user"], contents.Select(c => c!["role"]!.GetValue<string>()));
        var sentBack = Assert.Single(contents[1]!["parts"]!.AsArray())!;
        Assert.Equal("dHMtMQ==", sentBack["thoughtSignature"]!.GetValue<string>());
        Assert.Equal("compare", sentBack["functionCall"]!["name"]!.GetValue<string>());
        var withResponse = Assert.Single(contents, c => c!["parts"]!.AsArray().Any(p => p!["functionResponse"] is not null))!;
        var functionResponse = Assert.Single(withResponse["parts"]!.AsArray())!["functionResponse"]!;
        Assert.Equal("compare", functionResponse["name"]!.GetValue<string>());
        Assert.Equal("less", functionResponse["response"]!["result"]!.GetValue<string>());
        // a generated id never goes back to the api
        Assert.Null(functionResponse["id"]);
        Assert.DoesNotContain(call.CallId, _server.Bodies[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Key_goes_in_the_request_but_never_into_the_raw_file_or_the_settings()
    {
        var dir = Directory.CreateTempSubdirectory("algotrace-raw-");
        try
        {
            var path = Path.Combine(dir.FullName, "run-test-0001.raw.jsonl");
            _server.Sequence(MockServer.Json(503, Unavailable), MockServer.Json(200, TextAnswer));
            using var client = Client(run: Run(path));

            var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

            Assert.Equal(Key, _server.Header(0, "x-goog-api-key"));
            Assert.Equal("run-test-0001.raw.jsonl#1", response.Extra(AdapterKeys.RawRef));
            var lines = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
            var line = JsonNode.Parse(Assert.Single(lines))!;
            Assert.Equal(1, Number(line["n"]));
            Assert.Equal("POST", line["method"]!.GetValue<string>());
            Assert.Equal([503L, 200], line["attempts"]!.AsArray().Select(a => Number(a!["status"])));
            Assert.Equal([2000L, 0], line["attempts"]!.AsArray().Select(a => Number(a!["wait_ms"])));
            Assert.Equal("STOP", line["attempts"]![1]!["body"]!["candidates"]![0]!["finishReason"]!.GetValue<string>());
            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
            Assert.DoesNotContain("x-goog-api-key", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Key, client.SettingsSent.ToJsonString(), StringComparison.Ordinal);
            // settings_sent is the part of the body it names, as sent
            var body = _server.Body(1);
            Assert.True(JsonNode.DeepEquals(client.SettingsSent["generationConfig"], body["generationConfig"]),
                $"{client.SettingsSent["generationConfig"]?.ToJsonString()} vs {body["generationConfig"]?.ToJsonString()}");
            Assert.True(JsonNode.DeepEquals(client.SettingsSent["toolConfig"], body["toolConfig"]),
                $"{client.SettingsSent["toolConfig"]?.ToJsonString()} vs {body["toolConfig"]?.ToJsonString()}");
            Assert.Equal("I will use bubble sort.", response.Text);
            Assert.Equal("stop", response.FinishReason?.Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_key_repeated_by_the_provider_is_hidden_in_the_raw_file_and_the_error()
    {
        var dir = Directory.CreateTempSubdirectory("algotrace-raw-");
        try
        {
            var path = Path.Combine(dir.FullName, "run-test-0001.raw.jsonl");
            _server.Sequence(MockServer.Json(400, $$$"""{"error":{"code":400,"message":"invalid key {{{Key}}}","status":"INVALID_ARGUMENT"}}"""));
            using var client = Client(run: Run(path));

            var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(Key, text, StringComparison.Ordinal);
            Assert.Contains("invalid key ***", text, StringComparison.Ordinal);
            Assert.Equal("1 attempt of the request for turn 1 failed with HTTP 400", response.Extra(AdapterKeys.ErrorMessage));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Missing_key_names_the_variable_and_not_a_value()
    {
        var hooks = new AdapterHooks { GetEnv = _ => null };

        var error = Assert.Throws<InvalidOperationException>(() => new GeminiClient(Gemini(_server.Url), Retry(), Run(), hooks));

        Assert.Contains(KeyVariable, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_429_waits_at_least_the_retry_delay_of_the_body()
    {
        const string Exhausted = """
            {"error":{"code":429,"message":"Resource has been exhausted (e.g. check quota).","status":"RESOURCE_EXHAUSTED",
             "details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"7s"}]}}
            """;
        _server.Sequence(MockServer.Json(429, Exhausted), MockServer.Json(200, TextAnswer));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(2, response.Extra(AdapterKeys.Attempts));
        Assert.Equal([7000L], _hooks.WaitsMs);
        var retry = Assert.Single(response.Retries())!;
        Assert.Equal(429, Number(retry["status"]));
        Assert.Equal("RESOURCE_EXHAUSTED", retry["error_type"]!.GetValue<string>());
        Assert.Equal(7000, Number(retry["wait_ms"]));
    }

    [Fact]
    public async Task A_429_waits_at_least_the_retry_after_header()
    {
        _server.Sequence(
            MockServer.Json(429, """{"error":{"code":429,"message":"slow down","status":"RESOURCE_EXHAUSTED"}}""", null, ("Retry-After", "3")),
            MockServer.Json(200, TextAnswer));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(2, response.Extra(AdapterKeys.Attempts));
        Assert.Equal([3000L], _hooks.WaitsMs);
    }

    [Theory]
    [InlineData("""{"error":{"code":429,"message":"slow down","status":"RESOURCE_EXHAUSTED"}}""", "900")]
    [InlineData("""{"error":{"code":429,"message":"Quota exceeded for metric: generate_content_free_tier_requests, quotaId: GenerateRequestsPerDayPerProjectPerModel-FreeTier","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"20s"}]}}""", null)]
    public async Task Daily_quota_stops_at_once(string body, string? retryAfter)
    {
        _server.Sequence(retryAfter is null
            ? MockServer.Json(429, body)
            : MockServer.Json(429, body, null, ("Retry-After", retryAfter)));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(AdapterErrorKinds.DailyLimit, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal(AdapterErrorKinds.DailyLimit, response.Extra(AdapterKeys.ErrorType));
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Empty(_hooks.WaitsMs);
        Assert.Equal(1, _server.Requests);
    }

    [Fact]
    public async Task A_400_is_not_retried()
    {
        _server.Sequence(MockServer.Json(400, """{"error":{"code":400,"message":"Invalid JSON payload received.","status":"INVALID_ARGUMENT"}}"""));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(AdapterErrorKinds.ApiError, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal("INVALID_ARGUMENT", response.Extra(AdapterKeys.ErrorType));
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Equal("1 attempt of the request for turn 1 failed with HTTP 400", response.Extra(AdapterKeys.ErrorMessage));
        Assert.Equal(1, _server.Requests);
    }

    [Fact]
    public async Task A_too_long_input_is_context_exceeded()
    {
        _server.Sequence(MockServer.Json(400,
            """{"error":{"code":400,"message":"The input token count (1200000) exceeds the maximum number of tokens allowed (1048576).","status":"INVALID_ARGUMENT"}}"""));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(AdapterErrorKinds.ContextExceeded, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal(1, _server.Requests);
    }

    [Fact]
    public void Provider_options_are_refused_and_not_dropped()
    {
        var model = Gemini(_server.Url);
        model = model with { Settings = model.Settings with { ProviderOptions = new JsonObject { ["candidateCount"] = 1 } } };

        Assert.Throws<NotSupportedException>(() => new GeminiClient(model, Retry(), Run(), _hooks.Create()));
    }

    GeminiClient Client(AdapterRunContext? run = null) => new(Gemini(_server.Url), Retry(), run ?? Run(), _hooks.Create());

    static long Number(JsonNode? node) => long.Parse(node!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
}
