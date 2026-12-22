namespace AlgoTrace.Prototype.Environment;

// prompt_variant values of common.v2 (protocol prompts.md section 10)
public static class PromptVariants
{
    public const string Main = "main";
    public const string NoAnnouncement = "no_announcement";
    public const string ParaOrder = "para_order";
    public const string ParaNames = "para_names";
    public const string ParaWording = "para_wording";
    public const string HanoiState = "hanoi_state";
    public const string CompareSymbols = "compare_symbols";

    public static IReadOnlyList<string> All { get; } =
        [Main, NoAnnouncement, ParaOrder, ParaNames, ParaWording, HanoiState, CompareSymbols];

    // tool names of para_names; argument names do not change
    public static IReadOnlyDictionary<string, string> ParaNamesMap { get; } = new Dictionary<string, string>
    {
        ["compare"] = "check_pair",
        ["swap"] = "exchange",
        ["move"] = "move_disk",
        ["read"] = "get_value",
        ["done"] = "finish",
    };
}

// task values of common.v2
public static class TaskFamilies
{
    public const string Sort = "sort";
    public const string Hanoi = "hanoi";
    public const string Search = "search";
}
