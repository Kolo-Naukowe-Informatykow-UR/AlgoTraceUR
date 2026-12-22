using System.Numerics;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// a hidden array of distinct numbers; compare and swap by position, done ends
public sealed class SortState : TaskState
{
    private readonly int[] _array;
    private readonly bool _symbols;

    public SortState(IEnumerable<int> array, ToolSet tools, bool compareSymbols = false) : base(tools)
    {
        _array = array.ToArray();
        _symbols = compareSymbols;
        if (tools.Task != TaskFamilies.Sort)
        {
            throw new ArgumentException($"tool set {tools.Name} is not for sort");
        }
    }

    public IReadOnlyList<int> Array => _array;

    // ascending; the values are distinct, so this is a[0] < a[1] < ...
    public override bool IsSolved => _array.Zip(_array.Skip(1)).All(p => p.First < p.Second);

    public override JsonNode? Snapshot() => new JsonObject { ["array"] = new JsonArray(_array.Select(v => (JsonNode)v).ToArray()) };

    protected override CallCheck Check(string tool, BigInteger[] values)
    {
        if (tool == "done")
        {
            return CallCheck.Valid;
        }

        // the first position out of range is the one in the message
        foreach (var value in values)
        {
            if (value < 0 || value >= _array.Length)
            {
                return Reject(ValidationErrors.OutOfRange, ToolMessages.PositionOutOfRange,
                    ("value", Text(value)), ("last_index", Text(_array.Length - 1)));
            }
        }

        return values[0] == values[1]
            ? Reject(ValidationErrors.SameIndex, ToolMessages.SameIndex)
            : CallCheck.Valid;
    }

    protected override string Execute(string tool, int[] values)
    {
        switch (tool)
        {
            case "compare":
                var less = _array[values[0]] < _array[values[1]];
                return _symbols
                    ? less ? ToolResults.LessSymbol : ToolResults.GreaterSymbol
                    : less ? ToolResults.Less : ToolResults.Greater;
            case "swap":
                (_array[values[0]], _array[values[1]]) = (_array[values[1]], _array[values[0]]);
                return ToolResults.Ok;
            case "done":
                return ToolResults.Accepted;
            default:
                throw new ArgumentException($"no tool {tool} in sort");
        }
    }
}
