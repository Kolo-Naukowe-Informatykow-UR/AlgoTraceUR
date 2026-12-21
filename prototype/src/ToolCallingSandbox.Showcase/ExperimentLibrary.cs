using System.Text.RegularExpressions;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Reporting;

namespace ToolCallingSandbox.Showcase;

// read only view of the experiment folders under one root: runs to replay and their metrics
public sealed partial class ExperimentLibrary(string? root)
{
    public string? Root { get; } = string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(root);

    // folders with a plan, instances and at least one run; names starting with '_' are not experiments
    public IReadOnlyList<string> Names() =>
        Root is null || !Directory.Exists(Root)
            ? []
            : [.. Directory.EnumerateDirectories(Root)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('_') && new RunStore(Path.Combine(Root, name)) is { HasRuns: true } store
                    && File.Exists(store.InstancesPath))
                .Order(StringComparer.Ordinal)];

    public object? Runs(string name) => Store(name) is { } store
        ? store.LoadRuns().Select(run => new
        {
            run.Spec,
            run.StartedAt,
            run.Success,
            run.EndReason,
            run.Calls,
            run.ReferenceCalls,
            run.CallBudget,
            run.ErrorEvents,
            run.InjectedFaults,
            run.InjectedTimeouts,
            run.Requests,
            run.InputTokens,
            run.OutputTokens,
            run.WallTimeSeconds,
        }).ToList()
        : null;

    public object? Run(string name, string runId)
    {
        if (Store(name) is not { } store || !RunIdPattern().IsMatch(runId))
        {
            return null;
        }

        var record = store.LoadRuns().FirstOrDefault(run => run.Spec.RunId == runId);
        return record is null ? null : new { Record = record, Instance = store.LoadInstances()[record.Spec.InstanceId] };
    }

    public object? Summary(string name)
    {
        if (Store(name) is not { } store)
        {
            return null;
        }

        var runs = store.LoadRuns();
        return new
        {
            Runs = runs.Count,
            Models = runs.GroupBy(run => run.Spec.ModelKey).Select(group => new
            {
                Key = group.Key,
                ModelId = group.First().Spec.ModelId,
                Runs = group.Count(),
                Successes = group.Count(run => run.Success),
                ProviderErrors = group.Count(run => run.EndReason == EndReasons.ProviderError),
                Requests = group.Sum(run => run.Requests),
                Attempts = group.Sum(run => run.Attempts),
                InputTokens = group.Sum(run => run.InputTokens),
                OutputTokens = group.Sum(run => run.OutputTokens),
                Calls = group.Sum(run => run.Calls),
                First = group.Min(run => run.StartedAt),
                Last = group.Max(run => run.StartedAt),
            }),
            Groups = Metrics.Groups(runs),
            Faults = Metrics.Faults(runs),
        };
    }

    private RunStore? Store(string name) =>
        Root is not null && Names().Contains(name, StringComparer.Ordinal) ? new RunStore(Path.Combine(Root, name)) : null;

    [GeneratedRegex("^[A-Za-z0-9._-]{1,120}$")]
    private static partial Regex RunIdPattern();
}
