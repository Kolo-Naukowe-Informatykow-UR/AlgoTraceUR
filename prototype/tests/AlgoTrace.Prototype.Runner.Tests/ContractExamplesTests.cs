using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// the same verdict as schemas/check_examples.py on the schema part: examples pass, invalid examples are rejected
public sealed class ContractExamplesTests
{
    public static TheoryData<string> Examples => Files(RepoRoot.Examples);

    public static TheoryData<string> InvalidExamples => Files(RepoRoot.InvalidExamples);

    [Fact]
    public void Every_schema_is_2020_12_with_the_id_of_its_file()
    {
        var files = Directory.GetFiles(RepoRoot.Schemas, "*.v2.schema.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var doc = JsonNode.Parse(ContractFiles.ReadText(file))!;
            Assert.Equal(ContractSchemas.Dialect, (string?)doc["$schema"]);
            Assert.EndsWith("/" + Path.GetFileName(file), (string?)doc["$id"]);
        }

        Assert.Equal(files.Length, ContractSchemas.Default.Names.Count);
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void Example_passes_its_schema(string file)
    {
        var path = Path.Combine(RepoRoot.Examples, file);
        var records = ContractFiles.ReadRecords(path);
        var errors = ErrorsOf(records, ContractFiles.SchemaFor(path));
        Assert.NotEmpty(records);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Theory]
    [MemberData(nameof(InvalidExamples))]
    public void Invalid_example_is_rejected(string file)
    {
        var path = Path.Combine(RepoRoot.InvalidExamples, file);
        var errors = ErrorsOf(ContractFiles.ReadRecords(path), ContractFiles.SchemaFor(path));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Csv_cells_are_typed_by_the_column_types_of_results_row()
    {
        var rows = ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, "results.example.csv"));
        var row = Assert.IsType<JsonObject>(rows[0]);
        Assert.Equal(System.Text.Json.JsonValueKind.Number, row["steps"]!.GetValueKind());
        Assert.Equal(System.Text.Json.JsonValueKind.True, row["parallel_tool_calls"]!.GetValueKind());
        Assert.Equal(System.Text.Json.JsonValueKind.String, row["run_id"]!.GetValueKind());
    }

    static List<string> ErrorsOf(IReadOnlyList<JsonNode?> records, string schema) =>
        [.. records.SelectMany((r, i) => ContractSchemas.Default.Errors(r, schema).Select(e => $"record {i + 1}: {e}"))];

    static TheoryData<string> Files(string folder) =>
        new(Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
}
