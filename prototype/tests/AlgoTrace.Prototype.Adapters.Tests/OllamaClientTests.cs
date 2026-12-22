using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using static AlgoTrace.Prototype.Adapters.Tests.AdapterFixtures;

namespace AlgoTrace.Prototype.Adapters.Tests;

// adapters.md section 8 for ollama: T8 and T12 on a fake http server; dropped connections and cancellation on a
// fake handler; the history as ollama gets it back; the probe of the local server
public sealed class OllamaClientTests : IDisposable
{
    const string CallAnswer = """
        {"model":"qwen3:8b","created_at":"2026-12-01T10:00:00Z",
         "message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"compare","arguments":{"j":1,"i":0}}}]},
         "done":true,"done_reason":"stop","prompt_eval_count":1880,"eval_count":25}
        """;

    const string StopAnswer = """
        {"model":"qwen3:8b","message":{"role":"assistant","content":"Done."},"done":true,"done_reason":"stop",
         "prompt_eval_count":1900,"eval_count":3}
        """;

    readonly MockServer _server = new();
    readonly TestHooks _hooks = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task T8_chat_body_options_and_raw_arguments()
    {
        _server.Sequence(MockServer.Json(200, CallAnswer));
        using var client = new OllamaClient(Ollama(_server.Url + "/v1"), Retry(), Run(seed: 4242), _hooks.Create());

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "swap", "done"), TestContext.Current.CancellationToken);

        Assert.Equal("/api/chat", Assert.Single(_server.Paths));
        var body = _server.Body(0);
        Assert.Equal("qwen3:8b", body["model"]!.GetValue<string>());
        Assert.False(body["stream"]!.GetValue<bool>());
        Assert.False(body["think"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"num_ctx":20480,"num_predict":2048,"seed":4242}"""), body["options"]),
            body["options"]!.ToJsonString());
        Assert.DoesNotContain("temperature", _server.Bodies[0], StringComparison.Ordinal);
        Assert.Equal(["compare", "swap", "done"], body["tools"]!.AsArray().Select(t => t!["function"]!["name"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"think":false,"options":{"num_ctx":20480,"num_predict":2048,"seed":4242}}"""),
            client.SettingsSent));
        var call = Assert.Single(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.Equal("""{"j":1,"i":0}""", call.Raw());
        Assert.Equal("call_1_0", call.CallId);
        Assert.Equal(1880, response.Usage?.InputTokenCount);
        Assert.Equal(25, response.Usage?.OutputTokenCount);
        Assert.Equal("tool_call", response.FinishReason?.Value);
        Assert.Equal("stop", response.Extra(AdapterKeys.FinishReasonRaw));
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Empty(response.Retries());
        Assert.Null(response.Extra(AdapterKeys.RawRef));
    }

    [Fact]
    public async Task T12_an_attempt_past_the_request_timeout_is_retried()
    {
        _server.Sequence(MockServer.Json(200, StopAnswer, TimeSpan.FromSeconds(3)), MockServer.Json(200, StopAnswer));
        using var client = new OllamaClient(Ollama(_server.Url, requestTimeoutS: 1), Retry(), Run(), _hooks.Create());

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(2, response.Extra(AdapterKeys.Attempts));
        var retry = Assert.Single(response.Retries())!;
        Assert.Null(retry["status"]);
        Assert.Equal("timeout", retry["error_type"]!.GetValue<string>());
        Assert.Equal(2000, Number(retry["wait_ms"]));
        Assert.Equal("Done.", response.Text);
    }

    [Fact]
    public async Task A_dropped_connection_is_retried_and_reported_without_a_status()
    {
        var handler = new FuncHandler((_, _) => throw new HttpRequestException("connection refused"));
        using var client = new OllamaClient(Ollama("http://localhost:11434"), Retry(2), Run(), _hooks.Create(handler));

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Calls);
        Assert.Equal(AdapterErrorKinds.ApiError, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal("network_error", response.Extra(AdapterKeys.ErrorType));
        Assert.Equal("3 attempts of the request for turn 1 failed with network_error", response.Extra(AdapterKeys.ErrorMessage));
        Assert.Equal([2000L, 4000], _hooks.WaitsMs);
        Assert.All(response.Retries(), r => Assert.Null(r!["status"]));
    }

    [Fact]
    public async Task Cancellation_during_the_wait_stops_the_request()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var handler = new FuncHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("busy") });
        var hooks = _hooks.Create(handler, async (wait, ct) =>
        {
            await cancel.CancelAsync();
            await System.Threading.Tasks.Task.Delay(wait, ct);
        });
        using var client = new OllamaClient(Ollama("http://localhost:11434"), Retry(), Run(), hooks);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), cancel.Token));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Earlier_answers_go_back_as_ollama_sent_them_and_results_by_tool_name()
    {
        _server.Sequence(MockServer.Json(200, CallAnswer), MockServer.Json(200, StopAnswer));
        using var client = new OllamaClient(Ollama(_server.Url), Retry(), Run(seed: 7), _hooks.Create());
        var history = SortTask();
        var options = Options(false, "compare", "done");

        var first = await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);
        var call = first.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
        history.AddRange(first.Messages);
        history.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "less")]));
        await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);

        var messages = _server.Body(1)["messages"]!.AsArray();
        Assert.Equal(["system", "user", "assistant", "tool"], messages.Select(m => m!["role"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(CallAnswer)!["message"], messages[2]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"role":"tool","tool_name":"compare","content":"less"}"""), messages[3]));
    }

    [Fact]
    public async Task Probe_reads_the_server_version_and_the_model_digest()
    {
        _server
            .Route("/api/version", MockServer.Json(200, """{"version":"0.40.16"}"""))
            .Route("/api/tags", MockServer.Json(200, """
                {"models":[{"name":"llama3:8b","model":"llama3:8b","digest":"aaa","details":{"quantization_level":"Q8_0"}},
                           {"name":"qwen3:8b","model":"qwen3:8b","digest":"3ff0a6455d92","details":{"quantization_level":"Q4_K_M"}}]}
                """));
        using var client = new OllamaClient(Ollama(_server.Url + "/v1"), Retry(), Run(), _hooks.Create());

        var info = await client.ProbeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new LocalServerInfo("ollama", "0.40.16", 20480, "Q4_K_M", "3ff0a6455d92"), info);
    }

    [Theory]
    [InlineData(null, "http://localhost:11434/")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/")]
    [InlineData("http://gpu-box:8080/", "http://gpu-box:8080/")]
    public void Base_url_drops_the_openai_suffix(string? configured, string expected) =>
        Assert.Equal(expected, OllamaClient.BaseUri(configured).ToString());

    static long Number(JsonNode? node) => long.Parse(node!.ToJsonString(), CultureInfo.InvariantCulture);
}
