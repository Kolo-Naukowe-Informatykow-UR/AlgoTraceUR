using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using static AlgoTrace.Prototype.Adapters.Tests.AdapterFixtures;

namespace AlgoTrace.Prototype.Adapters.Tests;

// adapters.md section 8 for anthropic on a fake http server: T1, T2, T5, T7, T9
public sealed class AnthropicClientTests : IDisposable
{
    const string Overloaded = """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""";

    const string TwoCalls = """
        {"id":"msg_1","type":"message","role":"assistant","model":"claude-haiku-5-5","stop_reason":"tool_use",
         "content":[
           {"type":"tool_use","id":"toolu_1","name":"compare","input":{"i":0,"j":1}},
           {"type":"tool_use","id":"toolu_2","name":"swap","input":{"i":0,"j":1}}],
         "usage":{"input_tokens":20,"cache_read_input_tokens":1760,"cache_creation_input_tokens":120,"output_tokens":25}}
        """;

    const string Thinking = """
        {"id":"msg_2","type":"message","role":"assistant","model":"claude-sonnet-5-5","stop_reason":"tool_use",
         "content":[
           {"type":"thinking","thinking":"compare the first pair","signature":"sig-abc"},
           {"type":"redacted_thinking","data":"red-1"},
           {"type":"tool_use","id":"toolu_1","name":"compare","input":{"i":0,"j":1}}],
         "usage":{"input_tokens":1400,"output_tokens":60}}
        """;

    const string Done = """
        {"id":"msg_3","type":"message","role":"assistant","model":"claude-sonnet-5-5","stop_reason":"end_turn",
         "content":[{"type":"text","text":"Done."}],"usage":{"input_tokens":1500,"output_tokens":5}}
        """;

    readonly MockServer _server = new();
    readonly TestHooks _hooks = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task T1_two_calls_keep_their_ids_and_raw_arguments()
    {
        _server.Sequence(MockServer.Json(200, TwoCalls));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(true, "compare", "swap", "done"), TestContext.Current.CancellationToken);

        var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
        Assert.Equal(["toolu_1", "toolu_2"], calls.Select(c => c.CallId));
        Assert.Equal(["compare", "swap"], calls.Select(c => c.Name));
        Assert.All(calls, c => Assert.Equal("""{"i":0,"j":1}""", c.Raw()));
        Assert.Equal("tool_call", response.FinishReason?.Value);
        Assert.Equal("tool_use", response.Extra(AdapterKeys.FinishReasonRaw));
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Equal("claude-haiku-5-5", response.ModelId);
        Assert.Equal("msg_1", response.ResponseId);
        Assert.Equal(["/v1/messages"], _server.Paths);
        Assert.Equal("2023-06-01", _server.Header(0, "anthropic-version"));
        // strict tool use from the model entry, the schema as the environment gave it
        var tool = _server.Body(0)["tools"]![0]!;
        Assert.True(tool["strict"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(Parameters("sort-v1", "compare"), tool["input_schema"]));
        Assert.True(client.StrictToolsSent);
    }

    [Fact]
    public async Task T2_two_529_answers_are_retried_with_backoff()
    {
        _server.Sequence(MockServer.Json(529, Overloaded), MockServer.Json(529, Overloaded), MockServer.Json(200, TwoCalls));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "swap", "done"), TestContext.Current.CancellationToken);

        Assert.Equal(3, response.Extra(AdapterKeys.Attempts));
        var retries = response.Retries();
        Assert.Equal([529L, 529], retries.Select(r => Number(r!["status"])));
        Assert.Equal(["overloaded_error", "overloaded_error"], retries.Select(r => r!["error_type"]!.GetValue<string>()));
        Assert.Equal([2000L, 4000], retries.Select(r => Number(r!["wait_ms"])));
        Assert.Equal([2000L, 4000], _hooks.WaitsMs);
        Assert.Equal(3, _server.Requests);
    }

    [Fact]
    public async Task T5_a_too_long_prompt_is_context_exceeded_without_a_retry()
    {
        _server.Sequence(MockServer.Json(400,
            """{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 250000 tokens > 200000 maximum"}}"""));
        using var client = Client();

        var response = await client.GetResponseAsync(SortTask(), Options(false, "compare", "done"), TestContext.Current.CancellationToken);

        Assert.Equal("error", response.FinishReason?.Value);
        Assert.Equal(AdapterErrorKinds.ContextExceeded, response.Extra(AdapterKeys.ErrorKind));
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Equal(1, _server.Requests);
        Assert.Empty(_hooks.WaitsMs);
    }

    [Fact]
    public async Task T7_the_key_never_reaches_the_records_and_cache_tokens_are_counted()
    {
        var dir = Directory.CreateTempSubdirectory("algotrace-raw-");
        try
        {
            var path = Path.Combine(dir.FullName, "run-test-0001.raw.jsonl");
            _server.Sequence(MockServer.Json(200, TwoCalls));
            using var client = Client(run: Run(path));

            var response = await client.GetResponseAsync(SortTask(), Options(true, "compare", "swap", "done"), TestContext.Current.CancellationToken);

            Assert.True(JsonNode.DeepEquals(Parse("""{"max_tokens":2048,"tool_choice":{"type":"auto"}}"""), client.SettingsSent),
                client.SettingsSent.ToJsonString());
            // the sdk sends the key as a bearer token, not as x-api-key
            Assert.Equal($"Bearer {Key}", _server.Header(0, "authorization"));
            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            foreach (var record in new[] { text, client.SettingsSent.ToJsonString() })
            {
                Assert.DoesNotContain(Key, record, StringComparison.Ordinal);
                Assert.DoesNotContain("x-api-key", record, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("authorization", record, StringComparison.OrdinalIgnoreCase);
            }

            var line = JsonNode.Parse(Assert.Single(await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken)))!;
            Assert.Equal(1, Number(line["n"]));
            Assert.Equal("run-test-0001.raw.jsonl#1", response.Extra(AdapterKeys.RawRef));
            var usage = response.Usage!;
            Assert.Equal(1900, usage.InputTokenCount);
            Assert.Equal(1760, usage.CachedInputTokenCount);
            Assert.Equal(120, usage.AdditionalCounts![AdapterKeys.CacheWrite]);
            Assert.Equal(25, usage.OutputTokenCount);
            Assert.Null(usage.ReasoningTokenCount);
            // the settings are the part of the body they name, as sent
            var body = _server.Body(0);
            foreach (var (name, value) in client.SettingsSent)
            {
                Assert.True(JsonNode.DeepEquals(value, body[name]), name);
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task T9_thinking_blocks_and_an_error_result_go_back_in_order()
    {
        _server.Sequence(MockServer.Json(200, Thinking), MockServer.Json(200, Done));
        using var client = Client(model: "claude-sonnet-5-5");
        var history = SortTask();
        var options = Options(false, "compare", "done");

        var first = await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);
        history.AddRange(first.Messages);
        history.Add(new ChatMessage(ChatRole.Tool,
        [
            new FunctionResultContent("toolu_1", "Error: index 7 is out of range.")
            {
                AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.IsError] = true },
            },
        ]));
        var second = await client.GetResponseAsync(history, options, TestContext.Current.CancellationToken);

        var request1 = _server.Body(0);
        Assert.True(JsonNode.DeepEquals(Parse("""{"type":"adaptive"}"""), request1["thinking"]));
        Assert.True(JsonNode.DeepEquals(Parse("""{"effort":"low"}"""), request1["output_config"]));
        var messages = _server.Body(1)["messages"]!.AsArray();
        var assistant = messages[^2]!;
        Assert.Equal("assistant", assistant["role"]!.GetValue<string>());
        var blocks = assistant["content"]!.AsArray();
        Assert.Equal(["thinking", "redacted_thinking", "tool_use"], blocks.Select(b => b!["type"]!.GetValue<string>()));
        Assert.Equal("sig-abc", blocks[0]!["signature"]!.GetValue<string>());
        Assert.Equal("red-1", blocks[1]!["data"]!.GetValue<string>());
        var user = messages[^1]!;
        Assert.Equal("user", user["role"]!.GetValue<string>());
        var result = Assert.Single(user["content"]!.AsArray())!;
        Assert.Equal("tool_result", result["type"]!.GetValue<string>());
        Assert.Equal("toolu_1", result["tool_use_id"]!.GetValue<string>());
        Assert.True(result["is_error"]!.GetValue<bool>());
        // reasoning comes back to the environment with its protected data
        var reasoning = first.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().ToList();
        Assert.Equal(["sig-abc", "red-1"], reasoning.Select(r => r.ProtectedData));
        Assert.Equal("stop", second.FinishReason?.Value);
        Assert.Equal("end_turn", second.Extra(AdapterKeys.FinishReasonRaw));
        Assert.DoesNotContain("disable_parallel_tool_use", _server.Bodies[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_key_names_the_variable()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new AnthropicClient(Claude(_server.Url), Retry(), Run(), new AdapterHooks { GetEnv = _ => null }));

        Assert.Contains(KeyVariable, error.Message, StringComparison.Ordinal);
    }

    AnthropicClient Client(AdapterRunContext? run = null, string model = "claude-haiku-5-5") =>
        new(Claude(_server.Url, model), Retry(), run ?? Run(), _hooks.Create());

    static long Number(JsonNode? node) => long.Parse(node!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
}
