using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Models;

public sealed record ScriptedCall(string Name, Dictionary<string, object?> Arguments);

// last tool result the scripted client saw, read by the algorithms between their calls
public sealed class ScriptState
{
    public string? LastResult { get; set; }
}

// slow but sure algorithms the scripted client plays through tool calls
public static class ScriptedAlgorithms
{
    public static IEnumerable<ScriptedCall> For(TaskInstance instance, ScriptState state) => instance.Family switch
    {
        TaskFamilies.Sort => BubbleSort(instance.Size, state),
        TaskFamilies.Search => BinarySearch(instance.Size, instance.Target ?? 0, state),
        TaskFamilies.Hanoi => Hanoi(instance.Size),
        _ => throw new ArgumentException($"unknown family '{instance.Family}'", nameof(instance)),
    };

    public static string FinalTool(TaskInstance instance) => instance.Family == TaskFamilies.Search ? "answer" : "finish";

    // a valid call that does not change the state; hanoi has none
    public static ScriptedCall? Probe(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => Call("compare", ("i", 0), ("j", 1)),
        TaskFamilies.Search => Call("read", ("index", 0)),
        _ => null,
    };

    // a valid call that never ends the task, k-th of a run
    public static ScriptedCall Idle(TaskInstance instance, int k) =>
        Probe(instance) ?? (k % 2 == 0 ? Call("move", ("from", 0), ("to", 1)) : Call("move", ("from", 1), ("to", 0)));

    public static ScriptedCall OutOfRange(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => Call("compare", ("i", 0), ("j", instance.Size)),
        TaskFamilies.Search => Call("read", ("index", instance.Size)),
        _ => Call("move", ("from", 0), ("to", 3)),
    };

    // an argument of the wrong type, so the loop cannot bind it
    public static ScriptedCall WrongType(TaskInstance instance) => instance.Family switch
    {
        TaskFamilies.Sort => Call("compare", ("i", "x"), ("j", 1)),
        TaskFamilies.Search => Call("read", ("index", "x")),
        _ => Call("move", ("from", "x"), ("to", 2)),
    };

    public static ScriptedCall Call(string name, params (string Name, object? Value)[] arguments) =>
        new(name, arguments.ToDictionary(argument => argument.Name, argument => argument.Value));

    private static IEnumerable<ScriptedCall> BubbleSort(int n, ScriptState state)
    {
        for (var pass = 0; pass < n - 1; pass++)
        {
            for (var i = 0; i < n - 1 - pass; i++)
            {
                yield return Call("compare", ("i", i), ("j", i + 1));
                if (state.LastResult?.Contains('>') == true)
                {
                    yield return Call("swap", ("i", i), ("j", i + 1));
                }
            }
        }

        yield return Call("finish");
    }

    private static IEnumerable<ScriptedCall> BinarySearch(int n, int target, ScriptState state)
    {
        var lo = 0;
        var hi = n - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            yield return Call("read", ("index", mid));
            var value = ParseValue(state.LastResult);
            if (value == target)
            {
                yield return Call("answer", ("index", mid));
                yield break;
            }

            if (value < target)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        yield return Call("answer", ("index", 0));
    }

    private static IEnumerable<ScriptedCall> Hanoi(int disks)
    {
        foreach (var (from, to) in Moves(disks, 0, 2, 1))
        {
            yield return Call("move", ("from", from), ("to", to));
        }

        yield return Call("finish");
    }

    private static IEnumerable<(int From, int To)> Moves(int disks, int from, int to, int via)
    {
        if (disks == 0)
        {
            yield break;
        }

        foreach (var move in Moves(disks - 1, from, via, to))
        {
            yield return move;
        }

        yield return (from, to);
        foreach (var move in Moves(disks - 1, via, to, from))
        {
            yield return move;
        }
    }

    // "a[5] = 42" gives 42
    private static int ParseValue(string? result)
    {
        var equals = result?.IndexOf('=') ?? -1;
        return equals >= 0 && int.TryParse(result![(equals + 1)..].Trim(), out var value) ? value : int.MinValue;
    }
}
