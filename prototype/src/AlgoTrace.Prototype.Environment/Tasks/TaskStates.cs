using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// builds the hidden state from one instance.v2 row
public static class TaskStates
{
    public static ITaskState Create(JsonObject instance, ToolSet tools, string? compareResultFormat)
    {
        var task = instance["task"]!.GetValue<string>();
        var n = (int)Integer(instance["n"]);
        var initial = instance["initial_state"]!.AsObject();
        if (task != tools.Task)
        {
            throw new ArgumentException($"instance of {task} with tool set {tools.Name}");
        }

        return task switch
        {
            TaskFamilies.Sort => new SortState(Sized(Ints(initial["array"]), n), tools, compareResultFormat == "symbols"),
            TaskFamilies.Hanoi => new HanoiState(initial["pegs"]!.AsArray().Select(Ints), tools),
            TaskFamilies.Search => new SearchState(Sized(Ints(initial["array"]), n),
                Integer(initial["target"]), (int)Integer(instance["answer"]), tools),
            _ => throw new ArgumentException($"unknown task {task}"),
        };
    }

    private static int[] Ints(JsonNode? array) => array!.AsArray().Select(v => (int)Integer(v)).ToArray();

    // an integer of the instance, whether the node was parsed or built in code
    public static long Integer(JsonNode? node) =>
        long.Parse(node!.ToJsonString(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture);

    private static int[] Sized(int[] array, int n) =>
        array.Length == n ? array : throw new ArgumentException($"the array has {array.Length} values, n is {n}");
}
