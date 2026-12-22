using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.TestSupport;

// reads contract files the way schemas/check_examples.py does: utf-8 without bom, lf only, lf after the last line
public static partial class ContractFiles
{
    // file name prefix of an example -> schema name
    public static readonly IReadOnlyDictionary<string, string> Prefixes = new Dictionary<string, string>
    {
        ["experiment-config"] = "experiment-config",
        ["instances"] = "instance",
        ["run"] = "run-event",
        ["results"] = "results-row",
        ["analyzer-result"] = "analyzer-result",
    };

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string SchemaFor(string path)
    {
        var prefix = Path.GetFileName(path).Split('.')[0];
        return Prefixes.TryGetValue(prefix, out var schema)
            ? schema
            : throw new InvalidDataException($"{Path.GetFileName(path)}: unknown prefix {prefix}");
    }

    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var name = Path.GetFileName(path);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            throw new InvalidDataException($"{name}: utf-8 with bom");
        }

        if (bytes.Contains((byte)'\r'))
        {
            throw new InvalidDataException($"{name}: cr in line endings (lf only)");
        }

        if (bytes.Length > 0 && bytes[^1] != (byte)'\n')
        {
            throw new InvalidDataException($"{name}: last line without lf");
        }

        return StrictUtf8.GetString(bytes);
    }

    public static IReadOnlyList<JsonNode?> ReadRecords(string path)
    {
        var text = ReadText(path);
        return Path.GetExtension(path) switch
        {
            ".json" => [JsonNode.Parse(text)],
            ".jsonl" => ParseJsonl(text, Path.GetFileName(path)),
            ".csv" => [.. ReadResultsCsv(text)],
            _ => throw new InvalidDataException($"{Path.GetFileName(path)}: unknown extension"),
        };
    }

    public static IReadOnlyList<JsonNode?> ParseJsonl(string text, string name = "jsonl")
    {
        var lines = text.Split('\n')[..^1];
        if (lines.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException($"{name}: empty line in jsonl");
        }

        return [.. lines.Select(line => JsonNode.Parse(line))];
    }

    // csv of results-row: header in the order of the schema properties, cells typed by the column types of the schema
    public static IReadOnlyList<JsonObject> ReadResultsCsv(string text)
    {
        var schemas = ContractSchemas.Default;
        var row = schemas.Document("results-row");
        var common = schemas.Document("common");
        var properties = row["properties"]!.AsObject();
        var rows = Csv.Parse(text);
        var header = rows[0];
        var expected = properties.Select(p => p.Key).ToList();
        if (!header.SequenceEqual(expected))
        {
            throw new InvalidDataException("csv header differs from the results-row properties");
        }

        var types = header.ToDictionary(h => h, h => TypesOf(properties[h]!.AsObject(), common));
        var output = new List<JsonObject>();
        foreach (var cells in rows.Skip(1))
        {
            if (cells.Count != header.Count)
            {
                throw new InvalidDataException("csv row with a different number of fields");
            }

            var record = new JsonObject();
            for (var i = 0; i < header.Count; i++)
            {
                record[header[i]] = Cell(cells[i], types[header[i]]);
            }

            output.Add(record);
        }

        return output;
    }

    static JsonNode? Cell(string cell, IReadOnlyList<string> types)
    {
        if (cell.Length == 0)
        {
            return null;
        }

        if (types.Contains("boolean"))
        {
            return cell switch { "true" => true, "false" => false, _ => cell };
        }

        if (types.Contains("integer") && IntegerCell().IsMatch(cell))
        {
            return long.Parse(cell, CultureInfo.InvariantCulture);
        }

        if (types.Contains("number"))
        {
            return double.Parse(cell, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        return cell;
    }

    // json types a column may hold: from type, the $ref into common, the branches of oneOf, or the enum values
    static List<string> TypesOf(JsonObject schema, JsonObject common)
    {
        if (schema["type"] is JsonNode type)
        {
            return type is JsonArray many ? [.. many.Select(t => t!.GetValue<string>())] : [type.GetValue<string>()];
        }

        if (schema["$ref"] is JsonNode reference)
        {
            var name = reference.GetValue<string>().Split('/')[^1];
            return TypesOf(common["$defs"]![name]!.AsObject(), common);
        }

        if (schema["oneOf"] is JsonArray branches)
        {
            return [.. branches.SelectMany(b => TypesOf(b!.AsObject(), common))];
        }

        var values = schema["enum"] as JsonArray ?? ["x"];
        return [.. values.Select(v => v is null ? "null" : "string")];
    }

    [GeneratedRegex("^-?[0-9]+$")]
    private static partial Regex IntegerCell();
}
