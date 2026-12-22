using System.Text;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

public sealed record GeneratorSettings(
    string Series, long BaseSeed, long? BaseFaultSeed, int Repetitions, IReadOnlyDictionary<string, IReadOnlyList<int>> Sizes);

// instances for trials of the bench, not the generator of the study: it has its own name in every line and draws
// with System.Random from an fnv-1a hash of the seed and the instance_id
public static class InstanceGenerator
{
    public const string Name = "algotrace-prototype-fnv1a";
    public const string Version = "2";

    // the order of a file: task, n, rep
    static readonly string[] Tasks = [TaskFamilies.Sort, TaskFamilies.Hanoi, TaskFamilies.Search];

    public static IReadOnlyList<JsonObject> Generate(GeneratorSettings settings)
    {
        var rows = new List<JsonObject>();
        foreach (var task in Tasks)
        {
            foreach (var n in settings.Sizes.GetValueOrDefault(task, []).Distinct().Order())
            {
                if (n < (task == TaskFamilies.Hanoi ? 1 : 2))
                {
                    throw new RunnerException($"{task} with n = {n} has no instance to solve");
                }

                for (var rep = 0; rep < settings.Repetitions; rep++)
                {
                    rows.Add(Row(settings, task, n, rep, rows.Count));
                }
            }
        }

        return rows;
    }

    static JsonObject Row(GeneratorSettings settings, string task, int n, int rep, int idx)
    {
        var id = $"{task}-n{n}-r{rep:00}";
        var seed = settings.BaseSeed + idx;
        var random = new Random(unchecked((int)Fnv1a($"{seed}:{id}")));
        var (state, targetPresent, answer) = task switch
        {
            TaskFamilies.Sort => (new JsonObject { ["array"] = Json(Permutation(n, random)) }, (bool?)null, (int?)null),
            TaskFamilies.Hanoi => (new JsonObject
            {
                ["pegs"] = new JsonArray(Json(Enumerable.Range(1, n).Reverse()), new JsonArray(), new JsonArray()),
            }, null, null),
            _ => Search(n, rep, random),
        };
        return new JsonObject
        {
            ["schema_version"] = RunLoop.SchemaVersion,
            ["instance_id"] = id,
            ["series"] = settings.Series,
            ["idx"] = idx,
            ["task"] = task,
            ["n"] = n,
            ["rep"] = rep,
            ["seed"] = seed,
            ["generator"] = new JsonObject
            {
                ["name"] = Name,
                ["version"] = Version,
                ["base_seed"] = settings.BaseSeed,
                ["base_fault_seed"] = settings.BaseFaultSeed,
            },
            ["initial_state"] = state,
            ["target_present"] = targetPresent,
            ["answer"] = answer,
            ["fault_schedule"] = FaultSchedule(settings, task, n, idx),
            ["checks"] = Checks(task, n, state, targetPresent, answer),
        };
    }

    // a sorted permutation is drawn again (protocol design.md section 3)
    static int[] Permutation(int n, Random random)
    {
        var items = Enumerable.Range(1, n).ToArray();
        do
        {
            for (var i = n - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (items[i], items[j]) = (items[j], items[i]);
            }
        }
        while (items.SequenceEqual(items.Order()));
        return items;
    }

    // every second repetition has a target that is not in the array, inside its range
    static (JsonObject State, bool? TargetPresent, int? Answer) Search(int n, int rep, Random random)
    {
        var chosen = new SortedSet<int>();
        var missing = new List<int>();
        while (missing.Count == 0)
        {
            chosen.Clear();
            while (chosen.Count < n)
            {
                chosen.Add(random.Next(1, (10 * n) + 1));
            }

            missing = [.. Enumerable.Range(chosen.Min, chosen.Max - chosen.Min).Except(chosen)];
        }

        var values = chosen.ToArray();
        var present = rep % 2 == 0;
        var target = present ? values[random.Next(n)] : missing[random.Next(missing.Count)];
        return (new JsonObject { ["array"] = Json(values), ["target"] = target }, present, Array.IndexOf(values, target));
    }

    // the fault hits a call from [N, 3N] in sorting and [2^(n-2), 2^(n-1)] in hanoi (protocol fault-injection.md section 3)
    static JsonObject? FaultSchedule(GeneratorSettings settings, string task, int n, int idx)
    {
        if (settings.BaseFaultSeed is not { } baseSeed || task == TaskFamilies.Search)
        {
            return null;
        }

        var seed = baseSeed + idx;
        var (low, high) = task == TaskFamilies.Sort ? (n, 3 * n) : (Math.Max(1, (1 << n) / 4), (1 << n) / 2);
        return new JsonObject
        {
            ["fault_seed"] = seed,
            ["fault_position"] = new Random(unchecked((int)Fnv1a($"{seed}:fault"))).Next(low, high + 1),
        };
    }

    static JsonObject Checks(string task, int n, JsonObject state, bool? targetPresent, int? answer)
    {
        int[] array = state["array"] is JsonArray values ? [.. values.Select(v => v!.GetValue<int>())] : [];
        (string Name, bool Ok)[] checks = task switch
        {
            TaskFamilies.Sort =>
            [
                ("permutation", array.Order().SequenceEqual(Enumerable.Range(1, n))),
                ("not_sorted", !array.SequenceEqual(array.Order())),
            ],
            TaskFamilies.Hanoi => [("hanoi_start", state["pegs"]![0]!.AsArray().Count == n)],
            _ =>
            [
                ("strictly_increasing", array.Zip(array.Skip(1)).All(p => p.First < p.Second)),
                ("target_present", targetPresent == array.Contains(state["target"]!.GetValue<int>())),
                ("answer", answer == Array.IndexOf(array, state["target"]!.GetValue<int>())),
            ],
        };
        return new JsonObject
        {
            ["checked"] = new JsonArray([.. checks.Select(c => (JsonNode)c.Name)]),
            ["failed"] = new JsonArray([.. checks.Where(c => !c.Ok).Select(c => (JsonNode)c.Name)]),
        };
    }

    // 32 bits over utf-8 bytes, the same on every computer
    static uint Fnv1a(string text) =>
        Encoding.UTF8.GetBytes(text).Aggregate(2166136261u, (hash, b) => unchecked((hash ^ b) * 16777619u));

    static JsonArray Json(IEnumerable<int> values) => new([.. values.Select(v => (JsonNode)v)]);
}
