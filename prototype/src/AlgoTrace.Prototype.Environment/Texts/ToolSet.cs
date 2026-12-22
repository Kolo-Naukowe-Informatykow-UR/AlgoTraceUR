using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// one tool in the neutral form of protocol prompts.md section 8; the adapters change only the wrapping
public sealed record ToolDefinition(string Name, string MainName, string Description, JsonObject Parameters, bool Strict)
{
    public IReadOnlyList<string> ArgumentNames =>
        Parameters["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    public JsonObject ToNeutralJson() => new()
    {
        ["name"] = Name,
        ["description"] = Description,
        ["parameters"] = Parameters.DeepClone(),
        ["strict"] = Strict,
    };
}

// the tools of one family in one prompt variant, as sent to the model
public sealed class ToolSet
{
    // descriptions that change in a variant (protocol prompts.md section 10)
    private const string MoveWithPegs =
        "Moves the top disk of peg from_peg onto peg to_peg. Returns \"ok\" followed by the disks on each peg, "
        + "listed from bottom to top. A disk may never be put on a smaller disk.";

    private const string CompareWithSymbols =
        "Compares the numbers at positions i and j of the hidden array. Returns \"<\" if a[i] < a[j] and \">\" "
        + "if a[i] > a[j].";

    private static readonly IReadOnlyDictionary<string, string> Families = new Dictionary<string, string>
    {
        ["sort-v1"] = TaskFamilies.Sort,
        ["hanoi-v1"] = TaskFamilies.Hanoi,
        ["search-v1"] = TaskFamilies.Search,
    };

    private readonly Dictionary<string, ToolDefinition> _byName;

    private ToolSet(string name, string task, string variant, IReadOnlyList<ToolDefinition> tools)
    {
        Name = name;
        Task = task;
        Variant = variant;
        Tools = tools;
        Names = tools.Select(t => t.Name).ToArray();
        _byName = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
        Sha256 = CanonicalJson.Sha256(NeutralJson());
    }

    public string Name { get; }
    public string Task { get; }
    public string Variant { get; }
    public IReadOnlyList<ToolDefinition> Tools { get; }

    // tools.names of run_start: in the order of the definitions
    public IReadOnlyList<string> Names { get; }

    // tools.sha256 of run_start: the canonical json of the neutral definitions
    public string Sha256 { get; }

    public static IReadOnlyList<string> Known { get; } = Families.Keys.ToArray();

    public ToolDefinition? Find(string calledName) => _byName.GetValueOrDefault(calledName);

    public JsonArray NeutralJson() => new(Tools.Select(t => (JsonNode)t.ToNeutralJson()).ToArray());

    public static ToolSet For(string toolSet, string promptVariant)
    {
        if (!Families.TryGetValue(toolSet, out var task))
        {
            throw new ArgumentException($"unknown tool_set {toolSet}; known: {string.Join(", ", Families.Keys)}");
        }

        if (!PromptVariants.All.Contains(promptVariant))
        {
            throw new ArgumentException($"unknown prompt_variant {promptVariant}");
        }

        if (promptVariant is PromptVariants.ParaOrder or PromptVariants.ParaWording && task != TaskFamilies.Sort)
        {
            // the protocol writes these paraphrases for sorting only
            throw new ArgumentException($"prompt_variant {promptVariant} has texts for sort only, not for {task}");
        }

        var tools = Load(toolSet);
        tools = promptVariant switch
        {
            // sorting in para_order: done, swap, compare
            PromptVariants.ParaOrder => Enumerable.Reverse(tools).ToArray(),
            PromptVariants.ParaNames => tools.Select(t => t with { Name = PromptVariants.ParaNamesMap[t.MainName] })
                .ToArray(),
            PromptVariants.HanoiState => tools.Select(t => t.MainName == "move" ? t with { Description = MoveWithPegs } : t)
                .ToArray(),
            PromptVariants.CompareSymbols => tools
                .Select(t => t.MainName == "compare" ? t with { Description = CompareWithSymbols } : t).ToArray(),
            _ => tools,
        };
        return new ToolSet(toolSet, task, promptVariant, tools);
    }

    private static ToolDefinition[] Load(string toolSet)
    {
        using var stream = typeof(ToolSet).Assembly.GetManifestResourceStream($"tools.{toolSet}.json")
            ?? throw new InvalidOperationException($"tool definitions {toolSet} are not embedded");
        var array = JsonNode.Parse(stream)!.AsArray();
        return array.Select(n =>
        {
            var o = n!.AsObject();
            var name = o["name"]!.GetValue<string>();
            return new ToolDefinition(name, name, o["description"]!.GetValue<string>(),
                o["parameters"]!.AsObject().DeepClone().AsObject(), o["strict"]!.GetValue<bool>());
        }).ToArray();
    }
}
