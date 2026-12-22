using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.Environment;

// validation_error values of common.v2, in the order of checking (protocol prompts.md section 9)
public static class ValidationErrors
{
    public const string AfterDone = "after_done";
    public const string UnknownTool = "unknown_tool";
    public const string BadArguments = "bad_arguments";
    public const string OutOfRange = "out_of_range";
    public const string SameIndex = "same_index";
    public const string IllegalMove = "illegal_move";

    public static IReadOnlyList<string> InOrder { get; } =
        [AfterDone, UnknownTool, BadArguments, OutOfRange, SameIndex, IllegalMove];
}

// validation_detail values of illegal_move
public static class ValidationDetails
{
    public const string SamePeg = "same_peg";
    public const string EmptyPeg = "empty_peg";
    public const string LargerOnSmaller = "larger_on_smaller";
}

// results of executed calls (protocol prompts.md sections 9 and 10)
public static class ToolResults
{
    public const string Less = "less";
    public const string Greater = "greater";
    public const string LessSymbol = "<";
    public const string GreaterSymbol = ">";
    public const string Ok = "ok";
    public const string Accepted = "accepted";
}

// error texts of protocol prompts.md section 9, character for character, with their placeholders
public static partial class ToolMessages
{
    public const string UnknownTool =
        "Error: unknown tool \"{name}\". Available tools: {tools}. The call was not executed.";

    public const string BadArguments =
        "Error: invalid arguments for {name}. Expected arguments: {expected}. The call was not executed.";

    public const string PositionOutOfRange =
        "Error: position {value} is out of range. Valid positions are 0 to {last_index}. The call was not executed.";

    public const string PegOutOfRange =
        "Error: peg {value} does not exist. Valid pegs are 0, 1 and 2. The call was not executed.";

    public const string AnswerOutOfRange =
        "Error: {value} is not a valid answer. Give a position from 0 to {last_index}, or -1. The call was not executed.";

    public const string SameIndex = "Error: i and j must be different. The call was not executed.";

    public const string EmptyPeg = "Error: illegal move, peg {from_peg} has no disks. The call was not executed.";

    public const string LargerOnSmaller =
        "Error: illegal move, a disk cannot be put on a smaller disk. The call was not executed.";

    public const string SamePeg =
        "Error: illegal move, from_peg and to_peg must be different. The call was not executed.";

    public const string AfterDone = "Error: the task has already ended. The call was not executed.";

    // the order of the block in the protocol
    public static IReadOnlyList<string> All { get; } =
    [
        UnknownTool, BadArguments, PositionOutOfRange, PegOutOfRange, AnswerOutOfRange, SameIndex, EmptyPeg,
        LargerOnSmaller, SamePeg, AfterDone,
    ];

    // one pass over the template, so a value with braces (a tool name from the model) stays as it is
    public static string Format(string template, params (string Name, string Value)[] values)
    {
        var known = values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        return Placeholder().Replace(template, m => known.TryGetValue(m.Groups[1].Value, out var value)
            ? value
            : throw new ArgumentException($"no value for {{{m.Groups[1].Value}}} in: {template}"));
    }

    [GeneratedRegex(@"\{([a-z_]+)\}")]
    private static partial Regex Placeholder();
}
