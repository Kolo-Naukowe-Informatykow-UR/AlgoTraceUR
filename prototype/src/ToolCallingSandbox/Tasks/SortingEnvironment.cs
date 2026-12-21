using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace ToolCallingSandbox.Tasks;

public sealed class SortingEnvironment(TaskInstance instance) : TaskEnvironment(instance)
{
    private readonly int[] _items = instance.Items!.ToArray();

    public override string FinalToolName => "finish";

    public override IList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(Compare, "compare"),
        AIFunctionFactory.Create(Swap, "swap"),
        AIFunctionFactory.Create(Finish, "finish"),
    ];

    public override bool Verify() => _items.Zip(_items.Skip(1)).All(pair => pair.First <= pair.Second);

    public override string DescribeState() => string.Join(",", _items);

    [Description("Compares the hidden elements at positions i and j.")]
    private string Compare(
        [Description("zero-based position of the first element")] int i,
        [Description("zero-based position of the second element")] int j)
    {
        var error = CheckNotFinished() ?? Validate(i, j);
        if (error is not null)
        {
            return error;
        }

        var sign = _items[i] < _items[j] ? "<" : ">";
        return $"a[{i}] {sign} a[{j}]";
    }

    [Description("Swaps the hidden elements at positions i and j.")]
    private string Swap(
        [Description("zero-based position of the first element")] int i,
        [Description("zero-based position of the second element")] int j)
    {
        var error = CheckNotFinished() ?? Validate(i, j);
        if (error is not null)
        {
            return error;
        }

        (_items[i], _items[j]) = (_items[j], _items[i]);
        StateChanges++;
        return "ok";
    }

    [Description("Call once when the hidden list is sorted in ascending order. Ends the task.")]
    private string Finish()
    {
        if (CheckNotFinished() is { } error)
        {
            return error;
        }

        IsFinished = true;
        StateChanges++;
        return "finished";
    }

    private string? Validate(int i, int j)
    {
        if (i < 0 || i >= _items.Length || j < 0 || j >= _items.Length)
        {
            return Error("index_out_of_range", $"positions must be between 0 and {_items.Length - 1}");
        }

        return i == j ? Error("same_index", "i and j must be different") : null;
    }
}
