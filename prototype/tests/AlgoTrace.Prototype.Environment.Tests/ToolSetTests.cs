using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Environment.Tests;

public sealed class ToolSetTests
{
    [Theory]
    // sha256 of canonical_json of the section 8 blocks, computed with schemas/check_examples.py
    [InlineData("sort-v1", "f0b9424c66622706fc1be426a4a02f650a06bb957ffd19afaf189955e85263ed", "compare,swap,done")]
    [InlineData("hanoi-v1", "43c925f95382e6f7c61475fe295b1c4e0a8a67b0ae8212af8418cf819fc38c18", "move,done")]
    [InlineData("search-v1", "b4506b321a48ce017a97f61a732154bbf5443fbf9498ab49ccde5b8d215d25d5", "read,done")]
    public void Main_tool_set_has_the_names_and_the_hash_of_the_protocol(string name, string sha256, string names)
    {
        var tools = ToolSet.For(name, PromptVariants.Main);

        Assert.Equal(names.Split(','), tools.Names);
        Assert.Equal(sha256, tools.Sha256);
        Assert.All(tools.Tools, t => Assert.True(t.Strict));
    }

    [Fact]
    public void Para_order_reverses_the_sorting_tools()
    {
        Assert.Equal(["done", "swap", "compare"], ToolSet.For("sort-v1", PromptVariants.ParaOrder).Names);
    }

    [Theory]
    [InlineData("sort-v1", "check_pair,exchange,finish")]
    [InlineData("hanoi-v1", "move_disk,finish")]
    [InlineData("search-v1", "get_value,finish")]
    public void Para_names_renames_only_the_tools(string name, string names)
    {
        var main = ToolSet.For(name, PromptVariants.Main);
        var renamed = ToolSet.For(name, PromptVariants.ParaNames);
        var word = new Regex(@"\b(compare|swap|move|read|done)\b");

        Assert.Equal(names.Split(','), renamed.Names);
        Assert.Equal(main.Tools.Select(t => t.Name), renamed.Tools.Select(t => t.MainName));
        Assert.Equal(main.Tools.Select(t => t.Parameters.ToJsonString()), renamed.Tools.Select(t => t.Parameters.ToJsonString()));
        Assert.All(renamed.Tools, t => Assert.DoesNotMatch(word, t.Description));
        Assert.NotEqual(main.Sha256, renamed.Sha256);
    }

    [Theory]
    [InlineData(PromptVariants.NoAnnouncement)]
    [InlineData(PromptVariants.ParaWording)]
    [InlineData(PromptVariants.HanoiState)]
    public void Variants_without_tool_changes_keep_the_sorting_tools(string variant)
    {
        Assert.Equal(ToolSet.For("sort-v1", PromptVariants.Main).Sha256, ToolSet.For("sort-v1", variant).Sha256);
    }

    [Fact]
    public void Compare_symbols_changes_only_the_compare_description()
    {
        var main = ToolSet.For("sort-v1", PromptVariants.Main).NeutralJson();
        var symbols = ToolSet.For("sort-v1", PromptVariants.CompareSymbols).NeutralJson();

        Assert.False(JsonNode.DeepEquals(main[0], symbols[0]));
        Assert.True(JsonNode.DeepEquals(main[1], symbols[1]));
        Assert.True(JsonNode.DeepEquals(main[2], symbols[2]));
    }

    [Theory]
    [InlineData("sort-v2", PromptVariants.Main)]
    [InlineData("sort-v1", "paraphrase")]
    [InlineData("hanoi-v1", PromptVariants.ParaOrder)]
    [InlineData("search-v1", PromptVariants.ParaWording)]
    public void Unknown_tool_set_or_variant_without_texts_is_refused(string name, string variant)
    {
        Assert.Throws<ArgumentException>(() => ToolSet.For(name, variant));
    }
}
