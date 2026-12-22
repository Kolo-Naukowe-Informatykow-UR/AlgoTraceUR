using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Sdk = global::Anthropic;

namespace AlgoTrace.Prototype.Adapters;

// anthropic: the messages api through the Anthropic sdk with its retries off; the body is built here as json, so
// settings_sent is the same object the request carries, and the answer is mapped from the raw body
public sealed class AnthropicClient : ProviderChatClient
{
    const string DefaultApiVersion = "2023-06-01";

    readonly Sdk.AnthropicClient _client;
    readonly string _key;
    readonly JsonObject _settings;

    public AnthropicClient(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks = null)
        : base(model, retry, run, hooks)
    {
        _key = RequireKey();
        // the key is passed, so the sdk reads no credential from the environment; one attempt per call
        _client = new Sdk.AnthropicClient
        {
            ApiKey = _key,
            HttpClient = Http,
            MaxRetries = 0,
            Timeout = TimeSpan.FromSeconds(model.Timeouts.RequestTimeoutS + 5),
            BaseUrl = model.Api.BaseUrl ?? Sdk.Core.EnvironmentUrl.Production,
        };

        // the sdk sends its own anthropic-version and adds a second one from the parameters; the entry wins
        Recorder.FixedHeaders = new Dictionary<string, string>
        {
            ["anthropic-version"] = model.Api.ApiVersion ?? DefaultApiVersion,
        };
        _settings = Settings(model.Settings);
    }

    public override JsonObject SettingsSent => (JsonObject)_settings.DeepClone();

    // strict tool use comes from the model entry
    public override bool StrictToolsSent => Model.Settings.StrictTools;

    protected override string? Secret => _key;

    protected override async Task<ChatResponse> SendAttemptAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, int requestNumber, CancellationToken cancellationToken)
    {
        var body = Body(messages, options);
        var parameters = Sdk.Models.Messages.MessageCreateParams.FromRawUnchecked(
            rawHeaderData: new Dictionary<string, JsonElement>(),
            rawQueryData: new Dictionary<string, JsonElement>(),
            rawBodyData: body.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)));
        await _client.Messages.Create(parameters, cancellationToken);
        return Map(Recorder.Last!.Body!, requestNumber);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client.Dispose();
        }

        base.Dispose(disposing);
    }

    // max_tokens, sampling when set, thinking and effort (run-settings.md section 2), tool_choice, provider_options
    // as they are; no disable_parallel_tool_use
    static JsonObject Settings(GenerationSettings settings)
    {
        var result = new JsonObject { ["max_tokens"] = settings.MaxOutputTokens };
        if (settings.Temperature is { } temperature)
        {
            result["temperature"] = temperature;
        }

        if (settings.TopP is { } topP)
        {
            result["top_p"] = topP;
        }

        var reasoning = settings.Reasoning;
        if (reasoning.Mode != "none")
        {
            result["thinking"] = reasoning.BudgetTokens is { } budget
                ? new JsonObject { ["type"] = "enabled", ["budget_tokens"] = budget }
                : new JsonObject { ["type"] = "adaptive" };
        }

        if (reasoning.Effort is { } effort and not "none")
        {
            result["output_config"] = new JsonObject { ["effort"] = effort };
        }

        result["tool_choice"] = new JsonObject { ["type"] = ToolChoice(settings.ToolChoice) };
        foreach (var (name, value) in settings.ProviderOptions)
        {
            result[name] = value?.DeepClone();
        }

        return result;
    }

    static string ToolChoice(string toolChoice) => toolChoice switch
    {
        "required" => "any",
        "none" => "none",
        _ => "auto",
    };

    JsonObject Body(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        var body = new JsonObject { ["model"] = Model.Model };
        foreach (var (name, value) in _settings)
        {
            body[name] = value?.DeepClone();
        }

        if (options?.ToolMode is { } mode)
        {
            body["tool_choice"] = new JsonObject
            {
                ["type"] = mode switch
                {
                    RequiredChatToolMode => "any",
                    NoneChatToolMode => "none",
                    _ => "auto",
                },
            };
        }

        var system = string.Join("\n\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (system.Length > 0)
        {
            body["system"] = system;
        }

        body["messages"] = Messages(messages);
        var tools = new JsonArray();
        foreach (var tool in ProviderJson.Tools(options))
        {
            var entry = new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = JsonNode.Parse(tool.JsonSchema.GetRawText()),
            };
            if (StrictToolsSent)
            {
                entry["strict"] = true;
            }

            tools.Add(entry);
        }

        if (tools.Count > 0)
        {
            body["tools"] = tools;
        }

        return body;
    }

    // earlier answers go back as their raw blocks (thinking with its signature and redacted_thinking stay in order);
    // all results of a turn are tool_result blocks of one user message; neighbours of the same role are joined
    static JsonArray Messages(IReadOnlyList<ChatMessage> messages)
    {
        var result = new JsonArray();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
            {
                continue;
            }

            var (role, blocks) = message.Role == ChatRole.Assistant
                ? ("assistant", message.RawRepresentation is JsonArray raw ? (JsonArray)raw.DeepClone() : AssistantBlocks(message))
                : message.Role == ChatRole.Tool
                    ? ("user", new JsonArray([.. message.Contents.OfType<FunctionResultContent>().Select(Result)]))
                    : ("user", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message.Text }));
            if (result.Count > 0 && result[^1]!["role"]!.GetValue<string>() == role)
            {
                var content = result[^1]!["content"]!.AsArray();
                foreach (var block in blocks.ToList())
                {
                    blocks.Remove(block);
                    content.Add(block);
                }
            }
            else
            {
                result.Add(new JsonObject { ["role"] = role, ["content"] = blocks });
            }
        }

        return result;
    }

    static JsonArray AssistantBlocks(ChatMessage message)
    {
        var blocks = new JsonArray();
        foreach (var content in message.Contents)
        {
            JsonObject? block = content switch
            {
                TextReasoningContent { ProtectedData: { } data } reasoning when reasoning.Text.Length == 0 =>
                    new JsonObject { ["type"] = "redacted_thinking", ["data"] = data },
                TextReasoningContent { ProtectedData: { } signature } reasoning =>
                    new JsonObject { ["type"] = "thinking", ["thinking"] = reasoning.Text, ["signature"] = signature },
                TextContent { Text.Length: > 0 } text => new JsonObject { ["type"] = "text", ["text"] = text.Text },
                FunctionCallContent call => new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = call.CallId,
                    ["name"] = call.Name,
                    ["input"] = call.AdditionalProperties?.TryGetValue(AdapterKeys.ArgumentsRaw, out var raw) == true &&
                                raw is string text && Parse(text) is JsonObject input
                        ? input
                        : JsonSerializer.SerializeToNode(call.Arguments ?? new Dictionary<string, object?>()),
                },
                _ => null,
            };
            if (block is not null)
            {
                blocks.Add(block);
            }
        }

        return blocks;
    }

    static JsonObject Result(FunctionResultContent result)
    {
        var block = new JsonObject
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = result.CallId,
            ["content"] = ResultText(result),
        };
        if (result.AdditionalProperties?.TryGetValue(AdapterKeys.IsError, out var flag) == true &&
            flag is true or JsonElement { ValueKind: JsonValueKind.True })
        {
            block["is_error"] = true;
        }

        return block;
    }

    static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static ChatResponse Map(string body, int requestNumber)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var stopReason = ProviderJson.String(root, "stop_reason");
        var contents = new List<AIContent>();
        var hasBlocks = root.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array;
        var raw = hasBlocks ? JsonNode.Parse(blocks.GetRawText())!.AsArray() : new JsonArray();
        List<JsonElement> items = hasBlocks ? [.. blocks.EnumerateArray()] : [];
        var callIndex = 0;
        foreach (var block in items)
        {
            switch (ProviderJson.String(block, "type"))
            {
                case "text":
                    contents.Add(new TextContent(ProviderJson.String(block, "text") ?? ""));
                    break;
                case "thinking":
                    contents.Add(new TextReasoningContent(ProviderJson.String(block, "thinking") ?? "")
                    {
                        ProtectedData = ProviderJson.String(block, "signature"),
                    });
                    break;
                case "redacted_thinking":
                    contents.Add(new TextReasoningContent("") { ProtectedData = ProviderJson.String(block, "data") });
                    break;
                case "tool_use":
                    var argumentsRaw = block.TryGetProperty("input", out var input) ? ProviderJson.Compact(input) : "{}";
                    contents.Add(new FunctionCallContent(
                        CallId(ProviderJson.String(block, "id"), requestNumber, callIndex++),
                        ProviderJson.String(block, "name") ?? "",
                        ProviderJson.Arguments(argumentsRaw))
                    {
                        AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.ArgumentsRaw] = argumentsRaw },
                    });
                    break;
            }
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents) { RawRepresentation = raw })
        {
            ModelId = ProviderJson.String(root, "model"),
            ResponseId = ProviderJson.String(root, "id"),
            FinishReason = Finish(stopReason),
            Usage = Usage(root),
            AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.FinishReasonRaw] = stopReason },
        };
    }

    // input includes the cache reads and writes; cache_write goes as an additional count (adapters.md section 4.5)
    static UsageDetails Usage(JsonElement root)
    {
        var usage = root.TryGetProperty("usage", out var value) ? value : default;
        var input = ProviderJson.Long(usage, "input_tokens");
        var read = ProviderJson.Long(usage, "cache_read_input_tokens");
        var write = ProviderJson.Long(usage, "cache_creation_input_tokens");
        var details = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("output_tokens_details", out var d) ? d : default;
        var result = new UsageDetails
        {
            InputTokenCount = input is null && read is null && write is null ? null : (input ?? 0) + (read ?? 0) + (write ?? 0),
            CachedInputTokenCount = read,
            OutputTokenCount = ProviderJson.Long(usage, "output_tokens"),
            ReasoningTokenCount = ProviderJson.Long(details, "thinking_tokens"),
        };
        if (write is { } cacheWrite)
        {
            result.AdditionalCounts = new AdditionalPropertiesDictionary<long> { [AdapterKeys.CacheWrite] = cacheWrite };
        }

        return result;
    }

    // adapters.md section 4.4
    static ChatFinishReason Finish(string? raw) => raw switch
    {
        "tool_use" => new ChatFinishReason("tool_call"),
        "end_turn" or "stop_sequence" => ChatFinishReason.Stop,
        "max_tokens" or "model_context_window_exceeded" => ChatFinishReason.Length,
        "pause_turn" => new ChatFinishReason("pause"),
        "refusal" => ChatFinishReason.ContentFilter,
        _ => new ChatFinishReason("other"),
    };
}
