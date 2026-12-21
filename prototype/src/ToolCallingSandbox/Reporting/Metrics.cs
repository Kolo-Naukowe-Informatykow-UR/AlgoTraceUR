using ToolCallingSandbox.Agent;

namespace ToolCallingSandbox.Reporting;

public sealed record Interval(double Low, double High);

public sealed record Quartiles(double Q1, double Median, double Q3, double Min, double Max);

public sealed record GroupKey(string Experiment, string Model, string Family, int Size, double FaultRate);

public sealed record GroupMetrics(
    GroupKey Key,
    int N,
    int Successes,
    int ProviderErrors,
    double? Rate,
    Interval? Wilson,
    Quartiles? CallsEfficiency,
    Quartiles? CompareEfficiency,
    int EfficiencyRuns,
    double? InvalidShare,
    double? ValidationShare,
    double? BindingShare,
    double? UnknownShare,
    double? Recovery,
    double? BudgetStops,
    double? MeanRequests,
    double? CallsPerResponse,
    double? MeanInputTokens,
    double? MeanOutputTokens,
    double? MeanWallSeconds,
    double? MeanActiveSeconds,
    double? MedianRequestMs,
    IReadOnlyDictionary<string, int> EndReasonCounts);

public sealed record FaultRow(
    string Model,
    string Family,
    int Size,
    double FaultRate,
    int RunsWithFaults,
    int Successes,
    double? Rate,
    Interval? Wilson,
    double? BaselineRate);

public static class Metrics
{
    private const double Z = 1.96;

    // wilson score interval; no interval for n = 0
    public static Interval? WilsonInterval(int successes, int n)
    {
        if (n <= 0)
        {
            return null;
        }

        var p = (double)successes / n;
        var z2 = Z * Z;
        var denominator = 1 + z2 / n;
        var center = (p + z2 / (2 * n)) / denominator;
        var half = Z * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n)) / denominator;
        return new Interval(Math.Clamp(center - half, 0, 1), Math.Clamp(center + half, 0, 1));
    }

    // linear interpolation between order statistics (excel QUARTILE.INC)
    public static double Quantile(IReadOnlyList<double> values, double p)
    {
        var sorted = values.Order().ToList();
        var position = p * (sorted.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = Math.Min(lower + 1, sorted.Count - 1);
        return sorted[lower] + (position - lower) * (sorted[upper] - sorted[lower]);
    }

    public static Quartiles? QuartilesOf(IReadOnlyList<double> values) =>
        values.Count == 0
            ? null
            : new Quartiles(Quantile(values, 0.25), Quantile(values, 0.5), Quantile(values, 0.75), values.Min(), values.Max());

    public static IReadOnlyList<GroupMetrics> Groups(IEnumerable<RunRecord> runs) =>
        [.. runs
            .GroupBy(run => new GroupKey(run.Spec.Experiment, run.Spec.ModelKey, run.Spec.Family, run.Spec.Size, run.Spec.FaultRate))
            .OrderBy(group => group.Key.Experiment, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Model, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Family, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Size)
            .ThenBy(group => group.Key.FaultRate)
            .Select(group => Group(group.Key, group.ToList()))];

    public static GroupMetrics Group(GroupKey key, IReadOnlyList<RunRecord> all)
    {
        // provider errors are outside every denominator
        var runs = all.Where(run => run.EndReason != EndReasons.ProviderError).ToList();
        var n = runs.Count;
        var successful = runs.Where(run => run.Success).ToList();
        var calls = runs.Sum(run => (double)run.Calls);
        var requests = runs.Sum(run => (double)run.Requests);
        var errorEvents = runs.Sum(run => (double)run.ErrorEvents);

        double? Share(double part) => calls > 0 ? part / calls : null;
        double? Mean(Func<RunRecord, double> pick) => n > 0 ? runs.Average(pick) : null;

        var callEfficiency = successful.Where(run => run.ReferenceCalls > 0)
            .Select(run => (double)run.Calls / run.ReferenceCalls).ToList();
        var compareEfficiency = successful
            .Where(run => run.Compares is not null && run.LowerBoundCompares is > 0)
            .Select(run => (double)run.Compares!.Value / run.LowerBoundCompares!.Value).ToList();
        var latencies = runs.Select(run => run.MedianRequestMs).ToList();
        var successes = successful.Count;

        return new GroupMetrics(
            key,
            n,
            successes,
            all.Count - n,
            n > 0 ? (double)successes / n : null,
            WilsonInterval(successes, n),
            QuartilesOf(callEfficiency),
            QuartilesOf(compareEfficiency),
            successes,
            Share(runs.Sum(run => (double)run.ValidationErrors + run.BindingErrors + run.UnknownFunctions)),
            Share(runs.Sum(run => (double)run.ValidationErrors)),
            Share(runs.Sum(run => (double)run.BindingErrors)),
            Share(runs.Sum(run => (double)run.UnknownFunctions)),
            errorEvents > 0 ? runs.Sum(run => (double)run.RecoveredErrors) / errorEvents : null,
            n > 0 ? (double)runs.Count(run => run.EndReason is EndReasons.CallBudget or EndReasons.RoundLimit) / n : null,
            Mean(run => run.Requests),
            requests > 0 ? calls / requests : null,
            Mean(run => run.InputTokens),
            Mean(run => run.OutputTokens),
            Mean(run => run.WallTimeSeconds),
            Mean(run => run.ActiveTimeSeconds),
            latencies.Count > 0 ? Quantile(latencies, 0.5) : null,
            all.GroupBy(run => run.EndReason).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()));
    }

    // completion despite faults: runs that really had a fault, next to the fault free rate
    public static IReadOnlyList<FaultRow> Faults(IEnumerable<RunRecord> runs)
    {
        var valid = runs.Where(run => run.EndReason != EndReasons.ProviderError).ToList();
        var baseline = valid.Where(run => run.Spec.FaultRate == 0)
            .GroupBy(run => (run.Spec.ModelKey, run.Spec.Family, run.Spec.Size))
            .ToDictionary(group => group.Key, group => (double)group.Count(run => run.Success) / group.Count());

        return
        [.. valid
            .Where(run => run.Spec.FaultRate > 0 && run.InjectedFaults + run.InjectedTimeouts > 0)
            .GroupBy(run => (run.Spec.ModelKey, run.Spec.Family, run.Spec.Size, run.Spec.FaultRate))
            .OrderBy(group => group.Key.ModelKey, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Family, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Size)
            .ThenBy(group => group.Key.FaultRate)
            .Select(group =>
            {
                var count = group.Count();
                var successes = group.Count(run => run.Success);
                return new FaultRow(
                    group.Key.ModelKey,
                    group.Key.Family,
                    group.Key.Size,
                    group.Key.FaultRate,
                    count,
                    successes,
                    (double)successes / count,
                    WilsonInterval(successes, count),
                    baseline.TryGetValue((group.Key.ModelKey, group.Key.Family, group.Key.Size), out var rate) ? rate : null);
            })];
    }
}
