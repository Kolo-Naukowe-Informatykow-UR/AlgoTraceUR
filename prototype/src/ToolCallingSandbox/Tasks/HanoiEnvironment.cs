using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace ToolCallingSandbox.Tasks;

public sealed class HanoiEnvironment : TaskEnvironment
{
    // each peg holds disk numbers, the last one is on top
    private readonly List<int>[] _pegs = [[], [], []];

    public HanoiEnvironment(TaskInstance instance) : base(instance)
    {
        for (var disk = instance.Disks!.Value; disk >= 1; disk--)
        {
            _pegs[0].Add(disk);
        }
    }

    public override string FinalToolName => "finish";

    public override IList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(Move, "move"),
        AIFunctionFactory.Create(Finish, "finish"),
    ];

    public override bool Verify() => _pegs[2].Count == Instance.Disks;

    public override string DescribeState() =>
        string.Join(" | ", _pegs.Select((peg, index) => $"{index}:[{string.Join(",", peg)}]"));

    [Description("Moves the top disk from one peg to another. Pegs are 0, 1 and 2.")]
    private string Move(
        [Description("peg to take the top disk from")] int from,
        [Description("peg to put the disk on")] int to)
    {
        if (CheckNotFinished() is { } error)
        {
            return error;
        }

        if (from is < 0 or > 2 || to is < 0 or > 2)
        {
            return Error("invalid_peg", "pegs must be 0, 1 or 2");
        }

        if (from == to)
        {
            return Error("same_peg", "from and to must be different");
        }

        if (_pegs[from].Count == 0)
        {
            return Error("empty_peg", $"peg {from} has no disk");
        }

        var disk = _pegs[from][^1];
        if (_pegs[to].Count > 0 && _pegs[to][^1] < disk)
        {
            return Error("larger_on_smaller", $"disk {disk} cannot go on a smaller disk");
        }

        _pegs[from].RemoveAt(_pegs[from].Count - 1);
        _pegs[to].Add(disk);
        StateChanges++;
        return "ok";
    }

    [Description("Call once when all disks are on peg 2. Ends the task.")]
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
}
