using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// a hidden increasing array and a target; read by position, done(index) answers with a position or -1
public sealed class SearchState : TaskState
{
    private readonly int[] _array;
    private readonly long _target;
    private readonly int _answer;

    public SearchState(IEnumerable<int> array, long target, int answer, ToolSet tools) : base(tools)
    {
        _array = array.ToArray();
        _target = target;
        _answer = answer;
        if (tools.Task != TaskFamilies.Search)
        {
            throw new ArgumentException($"tool set {tools.Name} is not for search");
        }
    }

    // the answer given with done, null before it
    public int? Given { get; private set; }

    public override bool IsSolved => Given == _answer;

    // read does not change the state, so the record has no state
    public override JsonNode? Snapshot() => null;

    public override JsonNode State() => new JsonObject
    {
        ["array"] = new JsonArray(_array.Select(v => (JsonNode)v).ToArray()),
        ["target"] = _target,
    };

    protected override CallCheck Check(string tool, BigInteger[] values)
    {
        var value = values[0];
        var last = Text(_array.Length - 1);
        return tool switch
        {
            "read" when value < 0 || value >= _array.Length =>
                Reject(ValidationErrors.OutOfRange, ToolMessages.PositionOutOfRange,
                    ("value", Text(value)), ("last_index", last)),
            "done" when value < -1 || value >= _array.Length =>
                Reject(ValidationErrors.OutOfRange, ToolMessages.AnswerOutOfRange,
                    ("value", Text(value)), ("last_index", last)),
            _ => CallCheck.Valid,
        };
    }

    protected override string Execute(string tool, int[] values)
    {
        switch (tool)
        {
            case "read":
                return _array[values[0]].ToString(CultureInfo.InvariantCulture);
            case "done":
                Given = values[0];
                return ToolResults.Accepted;
            default:
                throw new ArgumentException($"no tool {tool} in search");
        }
    }
}
