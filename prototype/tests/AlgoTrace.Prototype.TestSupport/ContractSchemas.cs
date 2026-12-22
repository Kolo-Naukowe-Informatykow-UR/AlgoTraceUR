using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

namespace AlgoTrace.Prototype.TestSupport;

// the v2 schemas of the data contract, registered by $id so that references to common.v2 resolve; format is asserted
public sealed class ContractSchemas
{
    public const string Dialect = "https://json-schema.org/draft/2020-12/schema";

    static readonly EvaluationOptions Evaluation = new()
    {
        OutputFormat = OutputFormat.Hierarchical,
        RequireFormatValidation = true,
    };

    readonly Dictionary<string, JsonSchema> byName;
    readonly Dictionary<string, JsonObject> documents;

    ContractSchemas(Dictionary<string, JsonSchema> byName, Dictionary<string, JsonObject> documents)
    {
        this.byName = byName;
        this.documents = documents;
    }

    public static ContractSchemas Default { get; } = Load(RepoRoot.Schemas);

    public IReadOnlyCollection<string> Names => byName.Keys;

    // the schema document as json, e.g. to read the order of properties of results-row
    public JsonObject Document(string name) => documents[name];

    public static ContractSchemas Load(string folder)
    {
        var options = new BuildOptions { SchemaRegistry = new SchemaRegistry() };
        var byName = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);
        var documents = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        // common first, the others refer to it
        var files = Directory.GetFiles(folder, "*.v2.schema.json")
            .OrderBy(f => Path.GetFileName(f) == "common.v2.schema.json" ? 0 : 1)
            .ThenBy(f => Path.GetFileName(f), StringComparer.Ordinal);
        foreach (var file in files)
        {
            var text = ContractFiles.ReadText(file);
            var name = Path.GetFileName(file).Split('.')[0];
            documents[name] = JsonNode.Parse(text)!.AsObject();
            byName[name] = JsonSchema.FromText(text, options);
        }

        return new ContractSchemas(byName, documents);
    }

    public IReadOnlyList<string> Errors(JsonNode? record, string schemaName)
    {
        var element = JsonSerializer.SerializeToElement(record);
        var result = byName[schemaName].Evaluate(element, Evaluation);
        if (result.IsValid)
        {
            return [];
        }

        var errors = Causes(result);
        return errors.Count > 0 ? errors : ["/: invalid (no detail)"];
    }

    // errors that explain the failure, like the closest branch of check_examples.py: an "if" that does not hold is
    // no error, and of the failing branches of oneOf or anyOf only the one with the fewest errors is reported
    static List<string> Causes(EvaluationResults node)
    {
        if (node.IsValid)
        {
            return [];
        }

        var output = new List<string>();
        foreach (var (keyword, message) in node.Errors ?? new Dictionary<string, string>())
        {
            output.Add($"{Location(node)} ({keyword}): {message}");
        }

        var failed = (node.Details ?? []).Where(d => !d.IsValid && LastSegment(d, 0) != "if").ToList();
        var branches = failed.Where(d => LastSegment(d, 1) is "oneOf" or "anyOf").ToList();
        foreach (var child in failed.Except(branches))
        {
            output.AddRange(Causes(child));
        }

        if (branches.Count > 0)
        {
            output.AddRange(branches.Select(Causes).OrderBy(c => c.Count).First());
        }

        return output;
    }

    static string Location(EvaluationResults node) =>
        node.InstanceLocation.ToString() is { Length: > 0 } location ? location : "/";

    // segment of the evaluation path counted from the end (0 = last)
    static string? LastSegment(EvaluationResults node, int fromEnd)
    {
        var segments = node.EvaluationPath.ToString().Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > fromEnd ? segments[^(fromEnd + 1)] : null;
    }

    public bool IsValid(JsonNode? record, string schemaName) => Errors(record, schemaName).Count == 0;
}
