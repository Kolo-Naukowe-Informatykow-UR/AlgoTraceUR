using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.TestSupport;

// "equal to the example" = the same lines after the times are removed (ts, latency_ms, duration_ms)
public static class JsonlComparison
{
    public static readonly IReadOnlySet<string> TimeFields = new HashSet<string> { "ts", "latency_ms", "duration_ms" };

    public static JsonNode? WithoutTimes(JsonNode? record)
    {
        var copy = record?.DeepClone();
        Strip(copy);
        return copy;
    }

    // differences as "line n: expected ... actual ..."; empty when equal
    public static IReadOnlyList<string> Differences(IReadOnlyList<JsonNode?> expected, IReadOnlyList<JsonNode?> actual)
    {
        var output = new List<string>();
        if (expected.Count != actual.Count)
        {
            output.Add($"{actual.Count} lines, expected {expected.Count}");
        }

        for (var i = 0; i < Math.Min(expected.Count, actual.Count); i++)
        {
            var e = WithoutTimes(expected[i]);
            var a = WithoutTimes(actual[i]);
            if (!JsonNode.DeepEquals(e, a))
            {
                output.Add($"line {i + 1}:\n  expected {e?.ToJsonString()}\n  actual   {a?.ToJsonString()}");
            }
        }

        return output;
    }

    static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).Where(TimeFields.Contains).ToList())
                {
                    obj.Remove(key);
                }

                foreach (var (_, value) in obj)
                {
                    Strip(value);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Strip(item);
                }

                break;
        }
    }
}
