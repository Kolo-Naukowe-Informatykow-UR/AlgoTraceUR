namespace ToolCallingSandbox.Tasks;

public static class ReferenceAlgorithms
{
    // insertion sort on neighbours: compares + swaps + the final call
    public static int SortCalls(int[] items)
    {
        var a = items.ToArray();
        var calls = 0;
        for (var i = 1; i < a.Length; i++)
        {
            var j = i;
            while (j > 0)
            {
                calls++;
                if (a[j - 1] > a[j])
                {
                    calls++;
                    (a[j - 1], a[j]) = (a[j], a[j - 1]);
                    j--;
                }
                else
                {
                    break;
                }
            }
        }

        return calls + 1;
    }

    // binary search reads plus the answer call
    public static int SearchCalls(int[] values, int target)
    {
        var lo = 0;
        var hi = values.Length - 1;
        var reads = 0;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            reads++;
            if (values[mid] == target)
            {
                break;
            }

            if (values[mid] < target)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return reads + 1;
    }

    // 2^d - 1 moves plus the finish call
    public static int HanoiCalls(int disks) => 1 << disks;

    // information-theoretic minimum of comparisons: ceil(log2(n!))
    public static int LowerBoundCompares(int n) =>
        n < 2 ? 0 : (int)Math.Ceiling(Enumerable.Range(2, n - 1).Sum(k => Math.Log2(k)) - 1e-9);

    // twice the worst case of the slow algorithm, final tool included
    public static int CallBudget(string family, int size) => family switch
    {
        TaskFamilies.Sort => 2 * (size * (size - 1) + 1),
        TaskFamilies.Search => 2 * (size + 1),
        TaskFamilies.Hanoi => 2 * (1 << size),
        _ => throw new ArgumentException($"unknown family '{family}'", nameof(family)),
    };
}
