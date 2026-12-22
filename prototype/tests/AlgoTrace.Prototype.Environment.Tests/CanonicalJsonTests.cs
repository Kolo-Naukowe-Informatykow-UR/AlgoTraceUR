using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Environment.Tests;

public sealed class CanonicalJsonTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("2.0", "2")]
    [InlineData("0.8", "0.8")]
    [InlineData("1.25", "1.25")]
    [InlineData("-1.5", "-1.5")]
    [InlineData("1e2", "100")]
    [InlineData("1E21", "1e+21")]
    [InlineData("123456789012345678901", "123456789012345678901")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("0.0000001", "1e-7")]
    [InlineData("1.5e-7", "1.5e-7")]
    [InlineData("123.456", "123.456")]
    [InlineData("4.35", "4.35")]
    public void Numbers_take_the_form_of_check_examples(string literal, string canonical)
    {
        Assert.Equal(canonical, CanonicalJson.Number(literal));
    }

    [Fact]
    public void Keys_are_sorted_by_utf16_code_units_without_whitespace()
    {
        var node = JsonNode.Parse("""{"b": 1, "a": [true, null, "x\ny"], "B": {"é": "\u0001", "z": "\"\\"}}""");

        Assert.Equal("""{"B":{"z":"\"\\","é":"\u0001"},"a":[true,null,"x\ny"],"b":1}""", CanonicalJson.Serialize(node));
    }

    [Theory]
    [InlineData("experiment-config.pilot-sort.json", "run.bubble-sort-n5.jsonl")]
    [InlineData("experiment-config.faults-sort.json", "run.edge-cases-n3.jsonl")]
    public void Config_hash_and_run_id_of_the_examples_follow_the_rule(string config, string run)
    {
        var start = ContractFiles.ReadRecords(Path.Combine(RepoRoot.Examples, run))[0]!.AsObject();
        var configText = File.ReadAllText(Path.Combine(RepoRoot.Examples, config));
        var key = new JsonObject
        {
            ["series_id"] = start["series_id"]!.DeepClone(),
            ["config_sha256"] = start["config_sha256"]!.DeepClone(),
            ["model_key"] = start["model_key"]!.DeepClone(),
            ["instance_id"] = start["instance_id"]!.DeepClone(),
            ["repetition"] = start["repetition"]!.DeepClone(),
            ["run_attempt"] = start["run_attempt"]!.DeepClone(),
        };

        Assert.Equal(start["config_sha256"]!.GetValue<string>(), CanonicalJson.Sha256(JsonNode.Parse(configText)));
        Assert.Equal(start["run_id"]!.GetValue<string>(), CanonicalJson.Sha256(key)[..16]);
    }
}
