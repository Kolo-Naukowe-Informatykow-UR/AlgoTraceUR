namespace ToolCallingSandbox.Tasks;

public static class InstanceGenerator
{
    public static TaskInstance Create(int planSeed, string family, int size, int repetition)
    {
        var instanceId = $"{family}-{size}-r{repetition:00}";
        var seed = unchecked((int)StableHash.Fnv1a($"{planSeed}:{instanceId}"));
        var random = new Random(seed);
        var budget = ReferenceAlgorithms.CallBudget(family, size);

        switch (family)
        {
            case TaskFamilies.Sort:
            {
                var items = Enumerable.Range(1, size).ToArray();
                for (var i = items.Length - 1; i > 0; i--)
                {
                    var j = random.Next(i + 1);
                    (items[i], items[j]) = (items[j], items[i]);
                }

                return new TaskInstance(instanceId, family, size, seed, items, null, null, null,
                    ReferenceAlgorithms.SortCalls(items), ReferenceAlgorithms.LowerBoundCompares(size), budget);
            }
            case TaskFamilies.Search:
            {
                var chosen = new HashSet<int>();
                while (chosen.Count < size)
                {
                    chosen.Add(random.Next(1, 10 * size + 1));
                }

                var values = chosen.Order().ToArray();
                var target = values[random.Next(values.Length)];
                return new TaskInstance(instanceId, family, size, seed, null, values, target, null,
                    ReferenceAlgorithms.SearchCalls(values, target), null, budget);
            }
            case TaskFamilies.Hanoi:
                return new TaskInstance(instanceId, family, size, seed, null, null, null, size,
                    ReferenceAlgorithms.HanoiCalls(size), null, budget);
            default:
                throw new ArgumentException($"unknown family '{family}'", nameof(family));
        }
    }
}
