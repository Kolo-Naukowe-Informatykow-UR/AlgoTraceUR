using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace AlgoTrace.Prototype.Runner;

// the v2 schemas of schemas/, registered by $id; format is asserted; an error has a place and a rule, never a value
public sealed class SchemaValidator
{
    static readonly EvaluationOptions Evaluation = new()
    {
        OutputFormat = OutputFormat.Hierarchical,
        RequireFormatValidation = true,
    };

    readonly Dictionary<string, JsonSchema> _byName = new(StringComparer.Ordinal);

    public SchemaValidator(string folder)
    {
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        // common first, the others refer to it
        foreach (var name in new[] { "common", "experiment-config", "instance", "run-event", "results-row" })
        {
            var text = File.ReadAllText(Path.Combine(folder, $"{name}.v2.schema.json"));
            _byName[name] = JsonSchema.FromText(text, options);
            if (name == "results-row")
            {
                ResultColumns = [.. JsonNode.Parse(text)!["properties"]!.AsObject().Select(p => p.Key)];
            }
        }
    }

    // the header of the results csv: properties of results-row in their order
    public IReadOnlyList<string> ResultColumns { get; } = [];

    public IReadOnlyList<string> Errors(JsonNode? record, string schemaName)
    {
        var result = _byName[schemaName].Evaluate(JsonSerializer.SerializeToElement(record), Evaluation);
        return result.IsValid ? [] : [.. Causes(result).Distinct().DefaultIfEmpty("/: invalid")];
    }

    // an "if" that does not hold is no error; of the branches of oneOf or anyOf the closest one is reported
    static List<string> Causes(EvaluationResults node)
    {
        if (node.IsValid)
        {
            return [];
        }

        var output = (node.Errors ?? new Dictionary<string, string>()).Select(e => Describe(node, e.Key, e.Value)).ToList();
        var failed = (node.Details ?? []).Where(d => !d.IsValid && Segment(d, 0) != "if").ToList();
        var branches = failed.Where(d => Segment(d, 1) is "oneOf" or "anyOf").ToList();
        output.AddRange(failed.Except(branches).SelectMany(Causes));
        if (branches.Count > 0)
        {
            output.AddRange(branches.Select(Causes).OrderBy(c => c.Count).First());
        }

        return output;
    }

    static string Describe(EvaluationResults node, string keyword, string message)
    {
        var place = node.InstanceLocation.ToString();
        // a field that is not allowed: the place is its object
        if (Segment(node, 0) == "additionalProperties")
        {
            var cut = place.LastIndexOf('/');
            return $"{(cut > 0 ? place[..cut] : "/")} (additionalProperties): the field '{place[(cut + 1)..]}' is not allowed";
        }

        // what stands in a field for a key may be the key itself
        var rule = place.Contains("api_key", StringComparison.OrdinalIgnoreCase)
            ? "must be the name of an environment variable or null"
            : message;
        return $"{(place.Length > 0 ? place : "/")} ({keyword}): {rule}";
    }

    // segment of the evaluation path counted from the end (0 = last)
    static string? Segment(EvaluationResults node, int fromEnd)
    {
        var segments = node.EvaluationPath.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > fromEnd ? segments[^(fromEnd + 1)] : null;
    }
}
