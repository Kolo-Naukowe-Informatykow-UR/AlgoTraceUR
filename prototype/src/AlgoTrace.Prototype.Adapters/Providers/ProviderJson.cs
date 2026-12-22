using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Adapters;

// small helpers the providers share for raw answers and neutral tool declarations
internal static class ProviderJson
{
    // FunctionCallContent.Arguments from a raw object; the environment reads algotrace.arguments_raw anyway
    public static Dictionary<string, object?>? Arguments(JsonElement raw) =>
        raw.ValueKind == JsonValueKind.Object
            ? raw.EnumerateObject().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => (object?)g.Last().Value.Clone())
            : null;

    public static Dictionary<string, object?>? Arguments(string raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            return Arguments(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // an object of arguments written again without whitespace, in its own order and with its own number literals
    public static string Compact(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static IEnumerable<AIFunctionDeclaration> Tools(ChatOptions? options) =>
        options?.Tools?.OfType<AIFunctionDeclaration>() ?? [];

    public static bool StrictRequested(ChatOptions? options) =>
        options?.AdditionalProperties is { } extra && extra.TryGetValue(AdapterKeys.StrictTools, out var value) && value switch
        {
            bool flag => flag,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            _ => false,
        };

    public static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
            : null;
}
