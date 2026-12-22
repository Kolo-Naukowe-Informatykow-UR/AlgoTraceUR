using System.Text.Json;
using System.Text.Json.Nodes;
using Google.GenAI;
using Microsoft.Extensions.AI;
using G = Google.GenAI.Types;

namespace AlgoTrace.Prototype.Adapters;

// gcp.gen_ai: generateContent through Google.GenAI with its retries off; the answer is mapped from the raw body,
// because the sdk changes finish reasons and parses the arguments (adapters.md section 9)
public sealed class GeminiClient : ProviderChatClient
{
    readonly Client _client;
    readonly string _key;
    readonly JsonObject _settings;

    public GeminiClient(ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks = null)
        : base(model, retry, run, hooks)
    {
        if (model.Settings.ProviderOptions.Count > 0)
        {
            throw new NotSupportedException("the Gemini adapter of the bench sends no provider_options");
        }

        _key = RequireKey();
        // one attempt per call: the retry loop of the base class retries; the sdk timeout only backs up its timeout
        var http = new G.HttpOptions
        {
            Timeout = (int)Math.Ceiling(model.Timeouts.RequestTimeoutS * 1000) + 5000,
            RetryOptions = new G.HttpRetryOptions { Attempts = 1 },
        };
        if (model.Api.BaseUrl is { } baseUrl)
        {
            http.BaseUrl = baseUrl;
        }

        if (model.Api.ApiVersion is { } version)
        {
            http.ApiVersion = version;
        }

        _client = new Client(
            vertexAI: false,
            apiKey: _key,
            httpOptions: http,
            clientOptions: new G.ClientOptions { HttpClientFactory = () => Http });
        _settings = Settings(model.Settings);
    }

    public override JsonObject SettingsSent => (JsonObject)_settings.DeepClone();

    // the api has no strict mode
    public override bool StrictToolsSent => false;

    protected override string? Secret => _key;

    protected override async Task<ChatResponse> SendAttemptAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, int requestNumber, CancellationToken cancellationToken)
    {
        var (system, contents) = Contents(messages);
        await _client.Models.GenerateContentAsync(Model.Model, contents, Config(options, system), cancellationToken);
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

    // the same values Config puts into the request, in the names of the body
    static JsonObject Settings(GenerationSettings settings)
    {
        var generation = new JsonObject { ["maxOutputTokens"] = settings.MaxOutputTokens };
        if (settings.Temperature is { } temperature)
        {
            generation["temperature"] = temperature;
        }

        if (settings.TopP is { } topP)
        {
            generation["topP"] = topP;
        }

        if (settings.Seed is { } seed)
        {
            generation["seed"] = seed;
        }

        if (Thinking(settings.Reasoning) is { } thinking)
        {
            generation["thinkingConfig"] = thinking.ThinkingBudget is { } budget
                ? new JsonObject { ["thinkingBudget"] = budget }
                : new JsonObject { ["thinkingLevel"] = thinking.ThinkingLevel!.Value.Value };
        }

        return new JsonObject
        {
            ["generationConfig"] = generation,
            ["toolConfig"] = new JsonObject
            {
                ["functionCallingConfig"] = new JsonObject { ["mode"] = Mode(settings.ToolChoice).Value },
            },
        };
    }

    G.GenerateContentConfig Config(ChatOptions? options, G.Content? system)
    {
        var settings = Model.Settings;
        var tools = ProviderJson.Tools(options)
            .Select(t => new G.FunctionDeclaration { Name = t.Name, Description = t.Description, ParametersJsonSchema = t.JsonSchema })
            .ToList();
        return new G.GenerateContentConfig
        {
            SystemInstruction = system,
            MaxOutputTokens = settings.MaxOutputTokens,
            Temperature = settings.Temperature,
            TopP = settings.TopP,
            Seed = settings.Seed is { } seed ? checked((int)seed) : null,
            ThinkingConfig = Thinking(settings.Reasoning),
            Tools = tools.Count == 0 ? null : [new G.Tool { FunctionDeclarations = tools }],
            ToolConfig = new G.ToolConfig
            {
                FunctionCallingConfig = new G.FunctionCallingConfig { Mode = Mode(ToolChoice(options, settings)) },
            },
        };
    }

    static string ToolChoice(ChatOptions? options, GenerationSettings settings) => options?.ToolMode switch
    {
        RequiredChatToolMode => "required",
        NoneChatToolMode => "none",
        AutoChatToolMode => "auto",
        _ => settings.ToolChoice,
    };

    static G.FunctionCallingConfigMode Mode(string toolChoice) => toolChoice switch
    {
        "required" => G.FunctionCallingConfigMode.Any,
        "none" => G.FunctionCallingConfigMode.None,
        _ => G.FunctionCallingConfigMode.Auto,
    };

    // thinkingLevel from the effort; thinkingBudget for models with a budget (both at once give http 400)
    static G.ThinkingConfig? Thinking(ReasoningSettings reasoning)
    {
        if (reasoning.BudgetTokens is { } budget)
        {
            return new G.ThinkingConfig { ThinkingBudget = budget };
        }

        G.ThinkingLevel? level = reasoning.Effort switch
        {
            "minimal" => G.ThinkingLevel.Minimal,
            "low" => G.ThinkingLevel.Low,
            "medium" => G.ThinkingLevel.Medium,
            "high" => G.ThinkingLevel.High,
            _ => (G.ThinkingLevel?)null,
        };
        return level is null ? null : new G.ThinkingConfig { ThinkingLevel = level };
    }

    // system into systemInstruction; earlier answers from their raw parts (thoughtSignature stays); all results of
    // a turn in one user content with functionResponse; neighbours of the same role joined
    static (G.Content? System, List<G.Content> Contents) Contents(IReadOnlyList<ChatMessage> messages)
    {
        var names = CallNames(messages);
        var providerIds = messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
            .GroupBy(c => c.CallId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (g.Last().RawRepresentation as G.Part)?.FunctionCall?.Id, StringComparer.Ordinal);
        var system = new List<string>();
        var contents = new List<G.Content>();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System)
            {
                system.Add(message.Text);
                continue;
            }

            var (role, parts) = message.Role == ChatRole.Assistant
                ? ("model", message.RawRepresentation is G.Content raw ? raw.Parts ?? [] : ModelParts(message))
                : message.Role == ChatRole.Tool
                    ? ("user", message.Contents.OfType<FunctionResultContent>().Select(r => Result(r, names, providerIds)).ToList())
                    : ("user", [new G.Part { Text = message.Text }]);
            if (contents.Count > 0 && contents[^1].Role == role)
            {
                contents[^1].Parts!.AddRange(parts);
            }
            else
            {
                contents.Add(new G.Content { Role = role, Parts = [.. parts] });
            }
        }

        var instruction = system.Count == 0
            ? null
            : new G.Content { Parts = [new G.Part { Text = string.Join("\n\n", system) }] };
        return (instruction, contents);
    }

    static List<G.Part> ModelParts(ChatMessage message) =>
    [
        .. message.Contents.Select(content => content switch
        {
            TextReasoningContent reasoning => new G.Part { Text = reasoning.Text, Thought = true },
            TextContent text => new G.Part { Text = text.Text },
            FunctionCallContent call => new G.Part
            {
                FunctionCall = new G.FunctionCall
                {
                    Name = call.Name,
                    Args = call.Arguments?.ToDictionary(a => a.Key, a => a.Value!) ?? [],
                },
            },
            _ => null,
        }).OfType<G.Part>(),
    ];

    static G.Part Result(FunctionResultContent result, Dictionary<string, string> names, Dictionary<string, string?> providerIds) => new()
    {
        FunctionResponse = new G.FunctionResponse
        {
            // a generated call id never goes back to the api
            Id = providerIds.GetValueOrDefault(result.CallId),
            Name = names.GetValueOrDefault(result.CallId) ?? "",
            Response = new Dictionary<string, object> { ["result"] = ResultText(result) },
        },
    };

    static ChatResponse Map(string body, int requestNumber)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var candidate = root.TryGetProperty("candidates", out var candidates) &&
                        candidates.ValueKind == JsonValueKind.Array && candidates.GetArrayLength() > 0
            ? candidates[0]
            : default;
        var finishRaw = ProviderJson.String(candidate, "finishReason");
        var contents = new List<AIContent>();
        G.Content? raw = null;
        if (candidate.ValueKind == JsonValueKind.Object &&
            candidate.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
        {
            raw = G.Content.FromJson(content.GetRawText());
            var parts = content.TryGetProperty("parts", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().ToList()
                : [];
            var callIndex = 0;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                var sdkPart = raw?.Parts is { } sdkParts && i < sdkParts.Count ? sdkParts[i] : null;
                if (part.TryGetProperty("functionCall", out var call))
                {
                    // gemini sends an object; no args at all is an empty object
                    var argumentsRaw = call.TryGetProperty("args", out var args) ? ProviderJson.Compact(args) : "{}";
                    contents.Add(new FunctionCallContent(
                        CallId(ProviderJson.String(call, "id"), requestNumber, callIndex++),
                        ProviderJson.String(call, "name") ?? "",
                        ProviderJson.Arguments(argumentsRaw))
                    {
                        RawRepresentation = sdkPart,
                        AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.ArgumentsRaw] = argumentsRaw },
                    });
                }
                else if (ProviderJson.String(part, "text") is { } text)
                {
                    var thought = part.TryGetProperty("thought", out var flag) && flag.ValueKind == JsonValueKind.True;
                    contents.Add(thought
                        ? new TextReasoningContent(text) { RawRepresentation = sdkPart }
                        : new TextContent(text) { RawRepresentation = sdkPart });
                }
            }
        }

        var hasCalls = contents.OfType<FunctionCallContent>().Any();
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents) { RawRepresentation = raw })
        {
            ModelId = ProviderJson.String(root, "modelVersion"),
            ResponseId = ProviderJson.String(root, "responseId"),
            FinishReason = Finish(finishRaw, hasCalls),
            Usage = Usage(root),
            AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.FinishReasonRaw] = finishRaw },
        };
    }

    // input promptTokenCount, cached cachedContentTokenCount, output candidates + thoughts, reasoning thoughts
    static UsageDetails Usage(JsonElement root)
    {
        var meta = root.TryGetProperty("usageMetadata", out var value) ? value : default;
        var candidates = ProviderJson.Long(meta, "candidatesTokenCount");
        var thoughts = ProviderJson.Long(meta, "thoughtsTokenCount");
        return new UsageDetails
        {
            InputTokenCount = ProviderJson.Long(meta, "promptTokenCount"),
            CachedInputTokenCount = ProviderJson.Long(meta, "cachedContentTokenCount"),
            OutputTokenCount = candidates is null && thoughts is null ? null : (candidates ?? 0) + (thoughts ?? 0),
            ReasoningTokenCount = thoughts,
            TotalTokenCount = ProviderJson.Long(meta, "totalTokenCount"),
        };
    }

    // adapters.md section 4.4
    static ChatFinishReason Finish(string? raw, bool hasCalls) => raw switch
    {
        "STOP" when hasCalls => new ChatFinishReason("tool_call"),
        "STOP" => ChatFinishReason.Stop,
        "MAX_TOKENS" => ChatFinishReason.Length,
        "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" => ChatFinishReason.ContentFilter,
        "MALFORMED_FUNCTION_CALL" or "UNEXPECTED_TOOL_CALL" or "TOO_MANY_TOOL_CALLS" or "MISSING_THOUGHT_SIGNATURE"
            or "MALFORMED_RESPONSE" => new ChatFinishReason("error"),
        _ => new ChatFinishReason("other"),
    };
}
