using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Agent;

// fixed prompts per family; only the sizes and the target change
public static class Prompts
{
    private const string Rules = """
        A tool that cannot do what you asked returns a text that starts with 'error:' and changes nothing.
        Use as few tool calls as you can.
        """;

    public static string Instructions(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => $"""
            You sort a hidden list of {instance.Size} distinct integers in ascending order. You cannot see the values.
            Tools: compare(i, j) returns the order of the elements at positions i and j, for example 'a[0] < a[3]';
            swap(i, j) exchanges the two elements and returns 'ok'. Positions are zero-based, from 0 to {instance.Size - 1}.
            When the list is sorted, call finish() once. It ends the task; no tool works after it.
            {Rules}
            """,
        TaskFamilies.Search => $"""
            You search a hidden list of {instance.Size} distinct integers sorted in ascending order. You cannot see the values.
            Tools: read(index) returns the value at a position, for example 'a[5] = 42';
            answer(index) gives the position of the target value. Positions are zero-based, from 0 to {instance.Size - 1}.
            When you know the position of the target value, call answer(index) once. It ends the task; no tool works after it.
            {Rules}
            """,
        TaskFamilies.Hanoi => $"""
            You solve the Tower of Hanoi with {instance.Size} disks on pegs 0, 1 and 2. You cannot see the pegs.
            The disks are numbered from 1 (the smallest) to {instance.Size}; at the start all of them are on peg 0, the largest at the bottom.
            Tools: move(from, to) moves the top disk of peg 'from' onto peg 'to' and returns 'ok'. A disk may never go on a smaller disk.
            When all disks are on peg 2, call finish() once. It ends the task; no tool works after it.
            {Rules}
            """,
        _ => throw new ArgumentException($"unknown family '{instance.Family}'", nameof(instance)),
    };

    public static string TaskPrompt(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => $"Sort the hidden list of {instance.Size} elements.",
        TaskFamilies.Search => $"Find the index of the value {instance.Target} in the hidden sorted list of {instance.Size} distinct numbers.",
        TaskFamilies.Hanoi => $"Move all {instance.Size} disks from peg 0 to peg 2.",
        _ => throw new ArgumentException($"unknown family '{instance.Family}'", nameof(instance)),
    };
}
