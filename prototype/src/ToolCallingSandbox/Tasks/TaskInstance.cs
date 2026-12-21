namespace ToolCallingSandbox.Tasks;

public static class TaskFamilies
{
    public const string Sort = "sort";
    public const string Search = "search";
    public const string Hanoi = "hanoi";

    public static IReadOnlyList<string> All { get; } = [Sort, Search, Hanoi];
}

public sealed record TaskInstance(
    string InstanceId,
    string Family,
    int Size,
    int Seed,
    int[]? Items,
    int[]? Values,
    int? Target,
    int? Disks,
    int ReferenceCalls,
    int? LowerBoundCompares,
    int CallBudget);
