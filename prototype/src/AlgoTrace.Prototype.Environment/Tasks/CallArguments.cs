using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// arguments of a tool call as the provider sent them (arguments_raw); validation reads the literals, not a dictionary
public static class CallArguments
{
    // the arguments field of tool_call: one json object, or null (not json, not an object, a repeated key)
    public static JsonObject? Parse(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && !HasRepeatedKey(root)
                ? JsonObject.Create(root.Clone())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // integer values of exactly these keys, in this order; null means bad_arguments (a missing or extra key, or a
    // value that is not an integer literal: 1.5, 1.0, 1e2, "1", true, null)
    public static BigInteger[]? Integers(JsonObject? arguments, IReadOnlyList<string> names)
    {
        if (arguments is null || arguments.Count != names.Count)
        {
            return null;
        }

        var values = new BigInteger[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            if (!arguments.TryGetPropertyValue(names[i], out var node)
                || node is not JsonValue value
                || value.GetValueKind() != JsonValueKind.Number)
            {
                return null;
            }

            var literal = value.ToJsonString();
            if (!CanonicalJson.IsIntegerLiteral(literal))
            {
                return null;
            }

            values[i] = BigInteger.Parse(literal, CultureInfo.InvariantCulture);
        }

        return values;
    }

    private static bool HasRepeatedKey(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!seen.Add(property.Name) || HasRepeatedKey(property.Value))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(HasRepeatedKey);
            default:
                return false;
        }
    }
}
