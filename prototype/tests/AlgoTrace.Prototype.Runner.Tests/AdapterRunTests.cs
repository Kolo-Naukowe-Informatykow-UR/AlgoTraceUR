using System.Globalization;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// an adapter on fake http under the run loop: every line passes run-event.v2 and carries what the adapter measured
public sealed class AdapterRunTests
{
    const string Key = "sk-test-SECRET-123";

    [Fact]
    public async Task Ollama_adapter_under_the_loop_writes_valid_lines_with_retries_tokens_and_raw_refs()
    {
        var http = new FakeHttpHandler(
            (503, """{"error":"server busy"}"""),
            (200, Ollama("compare", """{"i":0,"j":1}""", 1880, 25)),
            (200, Ollama("swap", """{"i":0,"j":1}""", 1900, 20)),
            (200, Ollama("done", "{}", 1920, 15)));
        var dir = Directory.CreateTempSubdirectory("algotrace-run-");
        try
        {
            var spec = Runs.Spec(Runs.Sort(2, 1));
            var rawPath = Path.Combine(dir.FullName, spec.Header.RunId + ".raw.jsonl");
            using var client = new OllamaClient(Models.Ollama(), AdapterRetryOptions.Protocol,
                new AdapterRunContext(spec.Header.RunId, rawPath, 4242), Hooks(http));
            spec = spec with
            {
                Header = spec.Header with
                {
                    ModelKey = client.Model.ModelKey,
                    ModelRequested = client.Model.Model,
                    ModelVersion = client.Model.ModelVersion,
                    SettingsSent = client.SettingsSent,
                    StrictTools = client.StrictToolsSent,
                },
            };

            var (run, outcome) = await RunAsync(spec, client);

            Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
            Assert.Equal(3, run.Turns.Count);
            var first = run.Turns[0];
            Assert.Equal(2, Number(first["attempts"]));
            var retry = Assert.Single(first["retries"]!.AsArray())!;
            Assert.Equal(503, Number(retry["status"]));
            Assert.Equal("http_503", retry["error_type"]!.GetValue<string>());
            Assert.Equal(2000, Number(retry["wait_ms"]));
            Assert.Equal($"{spec.Header.RunId}.raw.jsonl#1", first["raw_ref"]!.GetValue<string>());
            Assert.Equal("qwen3:8b", first["model_returned"]!.GetValue<string>());
            Assert.Equal("stop", first["finish_reason_raw"]!.GetValue<string>());
            Assert.Equal("""{"i":0,"j":1}""", first["tool_calls"]![0]!["arguments_raw"]!.GetValue<string>());
            Assert.Equal(1880, Number(first["usage"]!["input"]));
            Assert.Equal(5700, Number(run.End["usage_total"]!["input"]));
            Assert.Equal(60, Number(run.End["usage_total"]!["output"]));
            Assert.Equal(["greater", "ok", "accepted"], run.Results);
            Assert.True(JsonNode.DeepEquals(client.SettingsSent, run.Start["settings_sent"]));
            Assert.Equal(3, (await File.ReadAllLinesAsync(rawPath, TestContext.Current.CancellationToken)).Length);
            Assert.Equal(4, http.Requests.Count);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Gemini_adapter_under_the_loop_sends_results_back_and_writes_valid_lines()
    {
        var http = new FakeHttpHandler(
            (200, Gemini("compare", """{"i":0,"j":1}""")),
            (200, Gemini("swap", """{"i":0,"j":1}""")),
            (200, Gemini("done", "{}")));
        var spec = Runs.Spec(Runs.Sort(2, 1));
        using var client = new GeminiClient(Models.Gemini(), AdapterRetryOptions.Protocol,
            new AdapterRunContext(spec.Header.RunId, null, null), Hooks(http));
        spec = spec with { Header = spec.Header with { Provider = "gcp.gen_ai", SettingsSent = client.SettingsSent } };

        var (run, outcome) = await RunAsync(spec, client);

        Assert.Equal(EndReasons.DoneSolved, outcome.EndReason);
        Assert.All(run.Turns, t =>
        {
            Assert.Equal("tool_call", t["finish_reason"]!.GetValue<string>());
            Assert.Equal("STOP", t["finish_reason_raw"]!.GetValue<string>());
            Assert.Equal(40, Number(t["usage"]!["output"]));
            Assert.Equal(30, Number(t["usage"]!["reasoning"]));
            Assert.Null(t["raw_ref"]);
        });
        // the third request carries both earlier answers and both results
        var contents = JsonNode.Parse(http.Requests[2].Body)!["contents"]!.AsArray();
        Assert.Equal(["user", "model", "user", "model", "user"], contents.Select(c => c!["role"]!.GetValue<string>()));
        Assert.Equal("greater", contents[2]!["parts"]![0]!["functionResponse"]!["response"]!["result"]!.GetValue<string>());
        Assert.All(http.Requests, r => Assert.DoesNotContain(Key, r.Body, StringComparison.Ordinal));
    }

    static async Task<(RecordedRun Run, RunOutcome Outcome)> RunAsync(RunSpec spec, Microsoft.Extensions.AI.IChatClient client)
    {
        var run = new RecordedRun();
        var outcome = await new RunLoop(new FakeClock(Runs.Start))
            .RunAsync(spec, client, run, NoCostGuard.Instance, TestContext.Current.CancellationToken);
        return (run, outcome);
    }

    static AdapterHooks Hooks(HttpMessageHandler http) => new()
    {
        InnerHandler = http,
        GetEnv = name => name == Models.KeyVariable ? Key : null,
        Delay = (_, _) => Task.CompletedTask,
        Jitter = () => 0.0,
    };

    static string Ollama(string tool, string arguments, int input, int output) => $$$"""
        {"model":"qwen3:8b","message":{"role":"assistant","content":"",
         "tool_calls":[{"function":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}]},
         "done":true,"done_reason":"stop","prompt_eval_count":{{{input}}},"eval_count":{{{output}}}}
        """;

    static string Gemini(string tool, string arguments) => $$$"""
        {"candidates":[{"content":{"role":"model","parts":[
           {"functionCall":{"name":"{{{tool}}}","args":{{{arguments}}}},"thoughtSignature":"c2lnLTE="}]},"finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":100,"candidatesTokenCount":10,"thoughtsTokenCount":30},
         "modelVersion":"gemini-4-hydrogen","responseId":"resp-{{{tool}}}"}
        """;

    static long Number(JsonNode? node) => long.Parse(node!.ToJsonString(), CultureInfo.InvariantCulture);
}
