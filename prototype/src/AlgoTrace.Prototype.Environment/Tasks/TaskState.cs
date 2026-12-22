using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// the verdict on one call: no error, or a validation_error with its detail and the text for the model
public sealed record CallCheck(string? Error, string? Detail, string? Message)
{
    public static CallCheck Valid { get; } = new(null, null, null);

    public bool IsValid => Error is null;
}

// the hidden state of one task; the run loop checks after_done itself, before Validate
public interface ITaskState
{
    ToolSet Tools { get; }

    bool IsSolved { get; }

    // unknown_tool, bad_arguments, out_of_range, same_index, illegal_move, in this order
    CallCheck Validate(string tool, JsonObject? arguments);

    // executes a call that passed Validate and returns the result (done: accepted, only for the record)
    string Apply(string tool, JsonObject arguments);

    // state_after: sort {array}, hanoi {pegs}, search null
    JsonNode? Snapshot();

    // final_state: the full hidden state, search {array, target} too
    JsonNode State();
}

// the checks every family shares: the tool name and the integer arguments of its definition
public abstract class TaskState(ToolSet tools) : ITaskState
{
    public ToolSet Tools { get; } = tools;

    public abstract bool IsSolved { get; }

    public CallCheck Validate(string tool, JsonObject? arguments)
    {
        var definition = Tools.Find(tool);
        if (definition is null)
        {
            return Reject(ValidationErrors.UnknownTool, ToolMessages.UnknownTool,
                ("name", tool), ("tools", string.Join(", ", Tools.Names)));
        }

        var values = CallArguments.Integers(arguments, definition.ArgumentNames);
        return values is null
            ? Reject(ValidationErrors.BadArguments, ToolMessages.BadArguments,
                ("name", tool), ("expected", Expected(definition)))
            : Check(definition.MainName, values);
    }

    public string Apply(string tool, JsonObject arguments)
    {
        var definition = Tools.Find(tool) ?? throw new ArgumentException($"unknown tool {tool}");
        var values = CallArguments.Integers(arguments, definition.ArgumentNames);
        if (values is null || !Check(definition.MainName, values).IsValid)
        {
            throw new InvalidOperationException($"only a valid call can be applied: {tool} {arguments.ToJsonString()}");
        }

        return Execute(definition.MainName, values.Select(v => (int)v).ToArray());
    }

    public abstract JsonNode? Snapshot();

    public virtual JsonNode State() => Snapshot()!;

    // range and rules of the family, by the main tool name (para_names maps the called name back)
    protected abstract CallCheck Check(string tool, BigInteger[] values);

    protected abstract string Execute(string tool, int[] values);

    protected static CallCheck Reject(string error, string template, params (string Name, string Value)[] values) =>
        new(error, null, ToolMessages.Format(template, values));

    protected static CallCheck RejectMove(string detail, string template, params (string Name, string Value)[] values) =>
        new(ValidationErrors.IllegalMove, detail, ToolMessages.Format(template, values));

    protected static string Text(BigInteger value) => value.ToString(CultureInfo.InvariantCulture);

    protected static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    // {expected}: i (integer), j (integer); none for done()
    private static string Expected(ToolDefinition definition)
    {
        var properties = definition.Parameters["properties"]!.AsObject();
        return definition.ArgumentNames.Count == 0
            ? "none"
            : string.Join(", ", definition.ArgumentNames.Select(a => $"{a} ({properties[a]!["type"]!.GetValue<string>()})"));
    }
}
