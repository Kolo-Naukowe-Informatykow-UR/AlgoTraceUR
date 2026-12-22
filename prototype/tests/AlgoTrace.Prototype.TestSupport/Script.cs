using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.TestSupport;

// responses of a fake model as an adapter gives them (environment.md section 4): short forms or turns of an example run
public sealed class Script
{
    public const string ArgumentsRaw = "algotrace.arguments_raw";
    public const string FinishReasonRaw = "algotrace.finish_reason_raw";
    public const string SystemFingerprint = "algotrace.system_fingerprint";
    public const string CacheWrite = "algotrace.cache_write";
    public const string LatencyMs = "algotrace.latency_ms";
    public const string Attempts = "algotrace.attempts";
    public const string Retries = "algotrace.retries";
    public const string RawRef = "algotrace.raw_ref";
    public const string ErrorKind = "algotrace.error_kind";
    public const string ErrorType = "algotrace.error_type";
    public const string ErrorMessage = "algotrace.error_message";

    private int _calls;

    public List<ChatResponse> Responses { get; } = [];

    public FakeChatClient Client(Action<int>? onRequest = null) => new(Responses, onRequest);

    // one turn with calls written "compare {"i":0,"j":1}"; a name alone has the arguments {}
    public Script Calls(params string[] calls)
    {
        var contents = calls.Select(call =>
        {
            var space = call.IndexOf(' ');
            var (name, raw) = space < 0 ? (call, "{}") : (call[..space], call[(space + 1)..]);
            return (AIContent)Call($"call_{++_calls}", name, raw);
        });
        return Add(Response([.. contents], ChatFinishReason.ToolCalls));
    }

    public Script Text(string text) => Add(Response([new TextContent(text)], ChatFinishReason.Stop));

    // a request that failed after all attempts: no content, the kind and the type of the error
    public Script Error(string kind, string type, string message)
    {
        var response = Response([], new ChatFinishReason("error"));
        response.AdditionalProperties![ErrorKind] = kind;
        response.AdditionalProperties[ErrorType] = type;
        response.AdditionalProperties[ErrorMessage] = message;
        return Add(response);
    }

    // token counts of the last turn
    public Script Usage(long? input, long? output, long? cachedInput = null, long? cacheWrite = null)
    {
        Responses[^1].Usage = UsageOf(input, cachedInput, cacheWrite, output, null);
        return this;
    }

    // the model turns of an example run, as the adapter of its provider would have returned them
    public static Script FromExample(IEnumerable<JsonNode?> records)
    {
        var script = new Script();
        foreach (var turn in records.OfType<JsonObject>().Where(r => (string?)r["event"] == "model_turn"))
        {
            script.Add(FromTurn(turn));
        }

        return script;
    }

    public static ChatResponse FromTurn(JsonObject turn)
    {
        var contents = new List<AIContent>();
        if (turn["text"] is JsonValue text)
        {
            contents.Add(new TextContent(text.GetValue<string>()));
        }

        if (turn["reasoning_text"] is JsonValue reasoning)
        {
            contents.Add(new TextReasoningContent(reasoning.GetValue<string>()));
        }

        foreach (var call in turn["tool_calls"]!.AsArray().OfType<JsonObject>())
        {
            contents.Add(Call((string)call["id"]!, (string)call["name"]!, (string)call["arguments_raw"]!));
        }

        var usage = turn["usage"]!.AsObject();
        var extra = new AdditionalPropertiesDictionary
        {
            [FinishReasonRaw] = (string?)turn["finish_reason_raw"],
            [LatencyMs] = (long)turn["latency_ms"]!,
            [Attempts] = (int)turn["attempts"]!,
            [RawRef] = (string?)turn["raw_ref"],
        };
        if (turn.ContainsKey("system_fingerprint"))
        {
            extra[SystemFingerprint] = (string?)turn["system_fingerprint"];
        }

        if (turn["retries"] is JsonArray retries)
        {
            extra[Retries] = retries.DeepClone();
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            ModelId = (string?)turn["model_returned"],
            ResponseId = (string?)turn["response_id"],
            FinishReason = new ChatFinishReason((string)turn["finish_reason"]!),
            Usage = UsageOf((long?)usage["input"], (long?)usage["cached_input"], (long?)usage["cache_write"],
                (long?)usage["output"], (long?)usage["reasoning"]),
            AdditionalProperties = extra,
        };
    }

    public static FunctionCallContent Call(string id, string name, string raw) =>
        new(id, name, Parsed(raw)) { AdditionalProperties = new() { [ArgumentsRaw] = raw } };

    private Script Add(ChatResponse response)
    {
        Responses.Add(response);
        return this;
    }

    private ChatResponse Response(List<AIContent> contents, ChatFinishReason reason) =>
        new(new ChatMessage(ChatRole.Assistant, contents))
        {
            ModelId = "fake-model-1",
            ResponseId = $"resp_{Responses.Count + 1}",
            FinishReason = reason,
            Usage = UsageOf(100, null, null, 10, null),
            AdditionalProperties = [],
        };

    private static UsageDetails UsageOf(long? input, long? cachedInput, long? cacheWrite, long? output, long? reasoning) =>
        new()
        {
            InputTokenCount = input,
            CachedInputTokenCount = cachedInput,
            OutputTokenCount = output,
            ReasoningTokenCount = reasoning,
            AdditionalCounts = cacheWrite is { } write ? new() { [CacheWrite] = write } : null,
        };

    // the library gets a dictionary; a string that is no json object gives none, as from a provider
    private static Dictionary<string, object?>? Parsed(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // a repeated key: the last one, as most parsers do
            var arguments = new Dictionary<string, object?>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                arguments[property.Name] = property.Value.Clone();
            }

            return arguments;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
