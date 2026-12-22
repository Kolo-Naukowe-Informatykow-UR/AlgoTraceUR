using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Adapters;

// ollama: POST /api/chat with stream false, think false and options (protocol run-settings.md sections 1, 2 and 5);
// every call of a turn goes back to the environment, none is executed here
public sealed class OllamaClient : ProviderChatClient
{
    public const string DefaultBaseUrl = "http://localhost:11434";

    static readonly JsonSerializerOptions BodyOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Uri _base;
    readonly string? _key;
    readonly JsonObject _settings;

    public OllamaClient(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks = null)
        : base(model, retry, run, hooks)
    {
        _base = BaseUri(model.Api.BaseUrl);
        _key = model.Api.ApiKeyEnv is null ? null : RequireKey();
        _settings = Settings(model, run.Seed);
    }

    public override JsonObject SettingsSent => (JsonObject)_settings.DeepClone();

    // /api/chat has no strict mode
    public override bool StrictToolsSent => false;

    protected override string? Secret => _key;

    // the example config still ends the address with /v1 of the openai layer (adapters.md section 10)
    public static Uri BaseUri(string? baseUrl)
    {
        var text = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
        if (text.EndsWith("/v1", StringComparison.Ordinal))
        {
            text = text[..^3];
        }

        return new Uri(text + "/");
    }

    // think, options and the provider options, as they go into the body
    static JsonObject Settings(ModelEntry model, long? runSeed)
    {
        var settings = model.Settings;
        var options = new JsonObject();
        if (model.Local is { } local)
        {
            options["num_ctx"] = local.ContextLength;
        }

        options["num_predict"] = settings.MaxOutputTokens;
        // the seed of the instance replaces the fixed seed of the config
        if ((runSeed ?? settings.Seed) is { } seed)
        {
            options["seed"] = seed;
        }

        if (settings.Temperature is { } temperature)
        {
            options["temperature"] = temperature;
        }

        if (settings.TopP is { } topP)
        {
            options["top_p"] = topP;
        }

        var result = new JsonObject
        {
            ["think"] = settings.Reasoning.Mode == "none" ? false : settings.Reasoning.Effort is { } effort ? effort : true,
            ["options"] = options,
        };
        foreach (var (name, value) in settings.ProviderOptions)
        {
            result[name] = value?.DeepClone();
        }

        return result;
    }

    public override async Task<LocalServerInfo?> ProbeAsync(CancellationToken cancellationToken)
    {
        using var version = await JsonAsync(HttpMethod.Get, "api/version", null, cancellationToken);
        using var tags = await JsonAsync(HttpMethod.Get, "api/tags", null, cancellationToken);
        var model = tags.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array
            ? models.EnumerateArray().FirstOrDefault(m => ProviderJson.String(m, "name") == Model.Model || ProviderJson.String(m, "model") == Model.Model)
            : default;
        var details = model.ValueKind == JsonValueKind.Object && model.TryGetProperty("details", out var d) ? d : default;
        return new LocalServerInfo(
            "ollama",
            ProviderJson.String(version.RootElement, "version") ?? "unknown",
            Model.Local?.ContextLength ?? 0,
            ProviderJson.String(details, "quantization_level"),
            ProviderJson.String(model, "digest"));
    }

    protected override async Task<ChatResponse> SendAttemptAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, int requestNumber, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = Model.Model,
            ["messages"] = Messages(messages),
            ["tools"] = Tools(options),
            ["stream"] = false,
        };
        foreach (var (name, value) in _settings)
        {
            body[name] = value?.DeepClone();
        }

        using var document = await JsonAsync(HttpMethod.Post, "api/chat", body, cancellationToken);
        return Map(document.RootElement, requestNumber);
    }

    async Task<JsonDocument> JsonAsync(HttpMethod method, string path, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(_base, path));
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(BodyOptions), Encoding.UTF8, "application/json");
        }

        if (_key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        }

        using var response = await Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"ollama answered HTTP {(int)response.StatusCode}", null, response.StatusCode);
        }

        return JsonDocument.Parse(text);
    }

    // system, user and tool messages by role; earlier answers as ollama sent them
    static JsonArray Messages(IReadOnlyList<ChatMessage> messages)
    {
        var names = CallNames(messages);
        var result = new JsonArray();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Tool)
            {
                foreach (var tool in message.Contents.OfType<FunctionResultContent>())
                {
                    result.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_name"] = names.GetValueOrDefault(tool.CallId) ?? "",
                        ["content"] = ResultText(tool),
                    });
                }
            }
            else if (message.Role == ChatRole.Assistant)
            {
                result.Add(message.RawRepresentation is JsonObject raw ? raw.DeepClone() : Assistant(message));
            }
            else
            {
                result.Add(new JsonObject
                {
                    ["role"] = message.Role == ChatRole.System ? "system" : "user",
                    ["content"] = message.Text,
                });
            }
        }

        return result;
    }

    static JsonObject Assistant(ChatMessage message)
    {
        var calls = new JsonArray();
        foreach (var call in message.Contents.OfType<FunctionCallContent>())
        {
            calls.Add(new JsonObject
            {
                ["function"] = new JsonObject
                {
                    ["name"] = call.Name,
                    ["arguments"] = JsonSerializer.SerializeToNode(call.Arguments ?? new Dictionary<string, object?>()),
                },
            });
        }

        var result = new JsonObject { ["role"] = "assistant", ["content"] = message.Text };
        if (calls.Count > 0)
        {
            result["tool_calls"] = calls;
        }

        return result;
    }

    static JsonArray Tools(ChatOptions? options) =>
    [
        .. ProviderJson.Tools(options).Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = JsonNode.Parse(t.JsonSchema.GetRawText()),
            },
        }),
    ];

    static ChatResponse Map(JsonElement root, int requestNumber)
    {
        var message = root.TryGetProperty("message", out var m) ? m : default;
        var contents = new List<AIContent>();
        if (ProviderJson.String(message, "thinking") is { Length: > 0 } thinking)
        {
            contents.Add(new TextReasoningContent(thinking));
        }

        if (ProviderJson.String(message, "content") is { Length: > 0 } text)
        {
            contents.Add(new TextContent(text));
        }

        var calls = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("tool_calls", out var list) &&
                    list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToList()
            : [];
        for (var i = 0; i < calls.Count; i++)
        {
            var function = calls[i].TryGetProperty("function", out var f) ? f : default;
            var arguments = function.ValueKind == JsonValueKind.Object && function.TryGetProperty("arguments", out var a) ? a : default;
            // ollama sends an object; a string is kept as it came
            var argumentsRaw = arguments.ValueKind switch
            {
                JsonValueKind.String => arguments.GetString()!,
                JsonValueKind.Undefined => "{}",
                _ => ProviderJson.Compact(arguments),
            };
            contents.Add(new FunctionCallContent(
                CallId(ProviderJson.String(calls[i], "id"), requestNumber, i),
                ProviderJson.String(function, "name") ?? "",
                ProviderJson.Arguments(argumentsRaw))
            {
                AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.ArgumentsRaw] = argumentsRaw },
            });
        }

        var doneReason = ProviderJson.String(root, "done_reason");
        var raw = message.ValueKind == JsonValueKind.Object ? JsonNode.Parse(message.GetRawText()) as JsonObject : null;
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents) { RawRepresentation = raw })
        {
            ModelId = ProviderJson.String(root, "model"),
            FinishReason = calls.Count > 0
                ? new ChatFinishReason("tool_call")
                : doneReason switch
                {
                    "stop" => ChatFinishReason.Stop,
                    "length" => ChatFinishReason.Length,
                    _ => new ChatFinishReason("other"),
                },
            Usage = new UsageDetails
            {
                InputTokenCount = ProviderJson.Long(root, "prompt_eval_count"),
                OutputTokenCount = ProviderJson.Long(root, "eval_count"),
            },
            AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.FinishReasonRaw] = doneReason },
        };
    }
}
