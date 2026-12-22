using System.Globalization;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Adapters;

// one call the algorithm wants to make; the driver writes the result of the environment before asking for the next
internal sealed class ScriptedStep(string role, JsonObject arguments)
{
    public string Role { get; } = role;
    public JsonObject Arguments { get; } = arguments;
    public string? Result { get; set; }
}

// correct algorithms as coroutines over the results of the environment: bubble sort, hanoi by recursion and binary
// search; they know only what a model knows, the size from the task text and the answers of the tools
internal static class ScriptedAlgorithms
{
    public static IEnumerable<ScriptedStep> Sort(int n)
    {
        for (var pass = 0; pass < n - 1; pass++)
        {
            var swapped = false;
            for (var i = 0; i < n - 1 - pass; i++)
            {
                var compare = new ScriptedStep("compare", new JsonObject { ["i"] = i, ["j"] = i + 1 });
                yield return compare;
                if (compare.Result is "greater" or ">")
                {
                    yield return new ScriptedStep("swap", new JsonObject { ["i"] = i, ["j"] = i + 1 });
                    swapped = true;
                }
            }

            if (!swapped)
            {
                break;
            }
        }

        yield return Done();
    }

    public static IEnumerable<ScriptedStep> Hanoi(int disks)
    {
        foreach (var step in Move(disks, 0, 2, 1))
        {
            yield return step;
        }

        yield return Done();
    }

    public static IEnumerable<ScriptedStep> Search(int n, long target)
    {
        int low = 0, high = n - 1, found = -1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var read = new ScriptedStep("read", new JsonObject { ["index"] = middle });
            yield return read;
            var value = long.Parse(read.Result!.Trim(), CultureInfo.InvariantCulture);
            if (value == target)
            {
                found = middle;
                break;
            }

            if (value < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        yield return new ScriptedStep("done", new JsonObject { ["index"] = found });
    }

    static IEnumerable<ScriptedStep> Move(int disks, int from, int to, int via)
    {
        if (disks == 0)
        {
            yield break;
        }

        foreach (var step in Move(disks - 1, from, via, to))
        {
            yield return step;
        }

        yield return new ScriptedStep("move", new JsonObject { ["from_peg"] = from, ["to_peg"] = to });
        foreach (var step in Move(disks - 1, via, to, from))
        {
            yield return step;
        }
    }

    static ScriptedStep Done() => new("done", []);
}
