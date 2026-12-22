using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Adapters.Tests;

// model entries of adapters.md section 8, the test key, recorded waits instead of sleeping and the sort tools
internal static class AdapterFixtures
{
    public const string KeyVariable = "TEST_KEY";
    public const string Key = "sk-test-SECRET-123";

    // the anthropic entries of the protocol: haiku without reasoning, sonnet with adaptive thinking at low effort
    public static ModelEntry Claude(string baseUrl, string model = "claude-haiku-5-5") => ModelEntry.FromJson(Parse($$"""
        {
          "model_key": "{{model}}", "provider": "anthropic", "model": "{{model}}", "model_version": "{{model}}",
          "api": { "base_url": "{{baseUrl}}", "api_version": "2023-06-01", "api_key_env": "{{KeyVariable}}" },
          "settings": {
            "temperature": null, "top_p": null, "seed": null,
            "max_output_tokens": {{(model == "claude-haiku-5-5" ? 2048 : 8192)}},
            "reasoning": {{(model == "claude-haiku-5-5"
                ? """{ "mode": "none", "effort": null, "budget_tokens": null }"""
                : """{ "mode": "adaptive", "effort": "low", "budget_tokens": null }""")}},
            "tool_choice": "auto", "parallel_tool_calls": true, "strict_tools": true, "provider_options": {}
          },
          "timeouts": { "request_timeout_s": 300, "run_timeout_s": 10800 },
          "local": null, "price": null
        }
        """));

    public static ModelEntry Gemini(string baseUrl, int requestTimeoutS = 300) => ModelEntry.FromJson(Parse($$"""
        {
          "model_key": "gemini-4-hydrogen", "provider": "gcp.gen_ai", "model": "gemini-4-hydrogen",
          "model_version": "gemini-4-hydrogen",
          "api": { "base_url": "{{baseUrl}}", "api_version": "v1beta", "api_key_env": "{{KeyVariable}}" },
          "settings": {
            "temperature": null, "top_p": null, "seed": null, "max_output_tokens": 8192,
            "reasoning": { "mode": "adaptive", "effort": "low", "budget_tokens": null },
            "tool_choice": "auto", "parallel_tool_calls": true, "strict_tools": true, "provider_options": {}
          },
          "timeouts": { "request_timeout_s": {{requestTimeoutS}}, "run_timeout_s": 10800 },
          "local": null, "price": null
        }
        """));

    // the ollama entry of experiment-config.pilot-sort.json with null temperature and top_p (adapters.md section 10)
    public static ModelEntry Ollama(string baseUrl, int requestTimeoutS = 600) => ModelEntry.FromJson(Parse($$"""
        {
          "model_key": "qwen3-8b", "provider": "ollama", "model": "qwen3:8b",
          "model_version": "3ff0a6455d92bdbdb6c26a07df9177bc24d2a492d8b2ef94e6e0b2d1323cc956",
          "api": { "base_url": "{{baseUrl}}", "api_version": null, "api_key_env": null },
          "settings": {
            "temperature": null, "top_p": null, "seed": 42, "max_output_tokens": 2048,
            "reasoning": { "mode": "none", "effort": null, "budget_tokens": null },
            "tool_choice": "auto", "parallel_tool_calls": true, "strict_tools": false, "provider_options": {}
          },
          "timeouts": { "request_timeout_s": {{requestTimeoutS}}, "run_timeout_s": 21600 },
          "local": { "server": "ollama", "server_version": "0.40.16", "context_length": 20480, "quantization": "Q4_K_M" },
          "price": null
        }
        """));

    public static AdapterRetryOptions Retry(int maxApiRetries = 5) => new(maxApiRetries, 2.0, 120.0);

    public static AdapterRunContext Run(string? rawLogPath = null, long? seed = null) =>
        new("run-test-0001", rawLogPath, seed);

    // tools of the bench, read from prompts/tools as the environment sends them; renames give paraphrased names
    public static IList<AITool> Tools(string toolSet, IReadOnlyDictionary<string, string>? renames = null, params string[] names)
    {
        var definitions = JsonNode.Parse(File.ReadAllText(ToolsFile(toolSet + ".json")))!.AsArray();
        return
        [
            .. definitions.Select(d => d!.AsObject())
                .Where(d => names.Length == 0 || names.Contains(d["name"]!.GetValue<string>()))
                .Select(d => (AITool)AIFunctionFactory.CreateDeclaration(
                    renames?.GetValueOrDefault(d["name"]!.GetValue<string>()) ?? d["name"]!.GetValue<string>(),
                    d["description"]!.GetValue<string>(),
                    JsonSerializer.SerializeToElement(d["parameters"]))),
        ];
    }

    public static JsonObject Parameters(string toolSet, string name) =>
        JsonNode.Parse(File.ReadAllText(ToolsFile(toolSet + ".json")))!.AsArray()
            .Single(d => d!["name"]!.GetValue<string>() == name)!["parameters"]!.AsObject();

    public static ChatOptions Options(bool strict, params string[] tools) => new()
    {
        Tools = Tools("sort-v1", null, tools),
        ToolMode = ChatToolMode.Auto,
        AllowMultipleToolCalls = true,
        AdditionalProperties = new() { [AdapterKeys.StrictTools] = strict },
    };

    public static List<ChatMessage> SortTask() =>
    [
        new(ChatRole.System, "You act in an environment that you can use only through the tools listed."),
        new(ChatRole.User, "There is a hidden array a of 5 distinct numbers at positions 0 to 4. You cannot see the numbers."),
    ];

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    static string ToolsFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "prompts", "tools", name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("prompts/tools not found above the test folder", name);
    }
}

// hooks of one test: the key in TEST_KEY only, waits recorded and not slept, no jitter
internal sealed class TestHooks
{
    public List<long> WaitsMs { get; } = [];

    public AdapterHooks Create(HttpMessageHandler? inner = null, Func<TimeSpan, CancellationToken, Task>? delay = null) => new()
    {
        InnerHandler = inner,
        GetEnv = name => name == AdapterFixtures.KeyVariable ? AdapterFixtures.Key : null,
        Delay = delay ?? ((wait, _) =>
        {
            WaitsMs.Add((long)wait.TotalMilliseconds);
            return System.Threading.Tasks.Task.CompletedTask;
        }),
        Jitter = () => 0.0,
    };
}

// an http handler that answers from a function, for failures wiremock cannot give (a dropped connection)
internal sealed class FuncHandler(Func<HttpRequestMessage, int, HttpResponseMessage> answer) : HttpMessageHandler
{
    public int Calls { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        return System.Threading.Tasks.Task.FromResult(answer(request, Calls));
    }
}

internal static class ResponseExtensions
{
    public static object? Extra(this ChatResponse response, string key) =>
        response.AdditionalProperties is { } extra && extra.TryGetValue(key, out var value) ? value : null;

    public static JsonArray Retries(this ChatResponse response) => (JsonArray)response.Extra(AdapterKeys.Retries)!;

    public static string Raw(this FunctionCallContent call) => (string)call.AdditionalProperties![AdapterKeys.ArgumentsRaw]!;
}
