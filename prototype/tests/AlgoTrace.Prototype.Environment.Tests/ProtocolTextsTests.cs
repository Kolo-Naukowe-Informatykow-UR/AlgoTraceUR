using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Environment.Tests;

// the stand's copies of the texts in prototype/prompts are the blocks of docs/protocol/prompts.md
public sealed class ProtocolTextsTests
{
    private static readonly ProtocolTexts Protocol = ProtocolTexts.Default;
    private static readonly string Prompts = RepoRoot.Combine("prototype", "prompts");
    private static readonly IReadOnlyDictionary<string, string> Texts = ExpectedTexts();

    public static TheoryData<string> TextFiles => new(Texts.Keys.Order(StringComparer.Ordinal));

    public static TheoryData<string, string> ToolFiles => new()
    {
        { "sort-v1", "8/Sortowanie" },
        { "hanoi-v1", "8/Hanoi" },
        { "search-v1", "8/Wyszukiwanie" },
    };

    [Theory]
    [MemberData(nameof(TextFiles))]
    public void Text_file_is_its_protocol_block(string file)
    {
        var text = PromptText.FromFile(ReadStrict(Path.Combine(Prompts, "p1", file)));

        Assert.Equal(Texts[file], text);
    }

    [Fact]
    public void Prompt_folder_holds_only_texts_with_a_rule()
    {
        var files = Directory.GetFiles(Path.Combine(Prompts, "p1"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(Prompts, "p1"), f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        Assert.Equal(Texts.Keys.Order(StringComparer.Ordinal), files);
    }

    [Theory]
    [MemberData(nameof(ToolFiles))]
    public void Tool_file_is_its_protocol_block_and_the_main_tool_set(string toolSet, string section)
    {
        var block = Protocol.Block(section, kind: "json");
        var file = ReadStrict(Path.Combine(Prompts, "tools", toolSet + ".json"));

        Assert.Equal(block + "\n", file);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(block), ToolSet.For(toolSet, PromptVariants.Main).NeutralJson()));
    }

    [Fact]
    public void Error_texts_are_the_lines_of_section_9()
    {
        var lines = Protocol.Block("9").Split('\n').Where(l => l.StartsWith("Error:", StringComparison.Ordinal));

        Assert.Equal(lines, ToolMessages.All);
    }

    [Fact]
    public void Variant_tool_descriptions_are_those_of_section_10()
    {
        var move = ToolSet.For("hanoi-v1", PromptVariants.HanoiState).Find("move")!;
        var compare = ToolSet.For("sort-v1", PromptVariants.CompareSymbols).Find("compare")!;

        Assert.Equal(Protocol.InlineAfter("10/`hanoi_state`", "Opis narzędzia `move`: "), move.Description);
        Assert.Equal(Protocol.InlineAfter("10/`compare_symbols`", "Opis narzędzia: "), compare.Description);
    }

    [Fact]
    public void Para_names_map_is_the_table_of_section_10()
    {
        Assert.Equal(ParaNames(), PromptVariants.ParaNamesMap.OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void No_text_for_the_model_has_a_forbidden_word()
    {
        var lists = ForbiddenWordLists().ToArray();
        Assert.Equal(2, lists.Length);
        var words = new Regex(string.Join("|", lists), RegexOptions.IgnoreCase);
        var texts = Directory.GetFiles(Prompts, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".txt" or ".json")
            .Select(File.ReadAllText)
            .Concat(ToolSet.Known.SelectMany(t => PromptVariants.All
                .Where(v => t == "sort-v1" || v is not (PromptVariants.ParaOrder or PromptVariants.ParaWording))
                .SelectMany(v => ToolSet.For(t, v).Tools.Select(d => d.ToNeutralJson().ToJsonString()))));

        var hits = texts.SelectMany(t => words.Matches(t).Select(m => m.Value)).Distinct().ToArray();

        Assert.Empty(hits);
    }

    private static IReadOnlyDictionary<string, string> ExpectedTexts()
    {
        var main = new Dictionary<string, string>
        {
            ["system"] = Protocol.Block("3"),
            ["sort"] = Protocol.Block("5/Sortowanie"),
            ["hanoi"] = Protocol.Block("5/Paliki i krążki (Hanoi)"),
            ["search"] = Protocol.Block("5/Wyszukiwanie"),
            ["reminder"] = Protocol.Block("7"),
        };
        var texts = main.ToDictionary(p => $"main/{p.Key}.txt", p => p.Value);

        // no_announcement: the task without the last paragraph (section 6)
        var announcement = "\n\n" + Protocol.Block("6");
        foreach (var task in new[] { "sort", "hanoi", "search" })
        {
            Assert.EndsWith(announcement, main[task]);
            texts[$"no_announcement/{task}.txt"] = main[task][..^announcement.Length];
        }

        texts["para_order/system.txt"] = Protocol.Block("10/`para_order`", 0);
        texts["para_order/sort.txt"] = Protocol.Block("10/`para_order`", 1);
        texts["para_wording/system.txt"] = Protocol.Block("10/`para_wording`", 0);
        texts["para_wording/sort.txt"] = Protocol.Block("10/`para_wording`", 1);

        // para_names: the whole word of every tool name in all main texts
        var names = ParaNames().ToDictionary();
        var word = new Regex(@"\b(" + string.Join("|", names.Keys) + @")\b");
        foreach (var (key, text) in main)
        {
            texts[$"para_names/{key}.txt"] = word.Replace(text, m => names[m.Value]);
        }

        texts["hanoi_state/hanoi.txt"] = ReplaceLine(main["hanoi"], "- move(", Protocol.Block("10/`hanoi_state`"));
        texts["compare_symbols/sort.txt"] = ReplaceLine(main["sort"], "- compare(", Protocol.Block("10/`compare_symbols`"));
        return texts;
    }

    private static IEnumerable<KeyValuePair<string, string>> ParaNames() =>
        Regex.Matches(Protocol.Section("10/`para_names`"), @"^\| `(\w+)` \| `(\w+)` \|$", RegexOptions.Multiline)
            .Skip(1) // the header: main | para_names
            .Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value))
            .OrderBy(p => p.Key, StringComparer.Ordinal);

    private static IEnumerable<string> ForbiddenWordLists() =>
        Regex.Matches(Protocol.Section("11"), @"^`([a-z|]+)`$", RegexOptions.Multiline).Select(m => m.Groups[1].Value);

    private static string ReplaceLine(string text, string prefix, string line)
    {
        var lines = text.Split('\n');
        Assert.Single(lines, l => l.StartsWith(prefix, StringComparison.Ordinal));
        return string.Join("\n", lines.Select(l => l.StartsWith(prefix, StringComparison.Ordinal) ? line : l));
    }

    // utf-8 without bom, lf only, one lf after the last line
    private static string ReadStrict(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], $"{path} starts with a bom");
        var text = new UTF8Encoding(false, true).GetString(bytes);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("\n", text);
        Assert.False(text.EndsWith("\n\n", StringComparison.Ordinal), $"{path} ends with an empty line");
        return text;
    }
}
