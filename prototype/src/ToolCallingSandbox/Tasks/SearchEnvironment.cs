using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace ToolCallingSandbox.Tasks;

public sealed class SearchEnvironment(TaskInstance instance) : TaskEnvironment(instance)
{
    private readonly int[] _values = instance.Values!;
    private int? _answer;

    public override string FinalToolName => "answer";

    public override IList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(Read, "read"),
        AIFunctionFactory.Create(Answer, "answer"),
    ];

    public override bool Verify() => _answer is { } index && _values[index] == Instance.Target;

    public override string DescribeState() => _answer is { } index ? $"answer={index}" : "answer=none";

    [Description("Reads the hidden sorted value at the given position.")]
    private string Read([Description("zero-based position")] int index)
    {
        var error = CheckNotFinished() ?? CheckIndex(index);
        return error ?? $"a[{index}] = {_values[index]}";
    }

    [Description("Gives the position of the target value. Ends the task.")]
    private string Answer([Description("zero-based position of the target")] int index)
    {
        var error = CheckNotFinished() ?? CheckIndex(index);
        if (error is not null)
        {
            return error;
        }

        _answer = index;
        IsFinished = true;
        StateChanges++;
        return "answered";
    }

    private string? CheckIndex(int index) =>
        index < 0 || index >= _values.Length
            ? Error("index_out_of_range", $"position must be between 0 and {_values.Length - 1}")
            : null;
}
