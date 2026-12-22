using System.Numerics;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// three pegs with disks 1..n, each peg listed from bottom to top; move takes the top disk, done ends
public sealed class HanoiState : TaskState
{
    private readonly List<int>[] _pegs;
    private readonly int _disks;
    private readonly bool _showPegs;

    public HanoiState(IEnumerable<IEnumerable<int>> pegs, ToolSet tools) : base(tools)
    {
        _pegs = pegs.Select(p => p.ToList()).ToArray();
        if (_pegs.Length != 3)
        {
            throw new ArgumentException("hanoi has three pegs");
        }

        if (tools.Task != TaskFamilies.Hanoi)
        {
            throw new ArgumentException($"tool set {tools.Name} is not for hanoi");
        }

        _disks = _pegs.Sum(p => p.Count);
        _showPegs = tools.Variant == PromptVariants.HanoiState;
    }

    public IReadOnlyList<IReadOnlyList<int>> Pegs => _pegs;

    // all disks on peg 2, the largest at the bottom
    public override bool IsSolved =>
        _pegs[0].Count == 0 && _pegs[1].Count == 0 && _pegs[2].SequenceEqual(Enumerable.Range(1, _disks).Reverse());

    public override JsonNode? Snapshot() => new JsonObject
    {
        ["pegs"] = new JsonArray(_pegs.Select(p => (JsonNode)new JsonArray(p.Select(d => (JsonNode)d).ToArray())).ToArray()),
    };

    protected override CallCheck Check(string tool, BigInteger[] values)
    {
        if (tool == "done")
        {
            return CallCheck.Valid;
        }

        foreach (var value in values)
        {
            if (value < 0 || value > 2)
            {
                return Reject(ValidationErrors.OutOfRange, ToolMessages.PegOutOfRange, ("value", Text(value)));
            }
        }

        // illegal_move details in the order same_peg, empty_peg, larger_on_smaller
        var (from, to) = ((int)values[0], (int)values[1]);
        if (from == to)
        {
            return RejectMove(ValidationDetails.SamePeg, ToolMessages.SamePeg);
        }

        if (_pegs[from].Count == 0)
        {
            return RejectMove(ValidationDetails.EmptyPeg, ToolMessages.EmptyPeg, ("from_peg", Text(from)));
        }

        return _pegs[to].Count > 0 && _pegs[to][^1] < _pegs[from][^1]
            ? RejectMove(ValidationDetails.LargerOnSmaller, ToolMessages.LargerOnSmaller)
            : CallCheck.Valid;
    }

    protected override string Execute(string tool, int[] values)
    {
        switch (tool)
        {
            case "move":
                var (from, to) = (values[0], values[1]);
                var disk = _pegs[from][^1];
                _pegs[from].RemoveAt(_pegs[from].Count - 1);
                _pegs[to].Add(disk);
                return _showPegs ? ToolResults.Ok + ". " + DescribePegs() : ToolResults.Ok;
            case "done":
                return ToolResults.Accepted;
            default:
                throw new ArgumentException($"no tool {tool} in hanoi");
        }
    }

    // hanoi_state: Peg 0: [3, 2]. Peg 1: []. Peg 2: [1].
    private string DescribePegs() =>
        string.Join(" ", _pegs.Select((p, i) => $"Peg {i}: [{string.Join(", ", p)}]."));
}
