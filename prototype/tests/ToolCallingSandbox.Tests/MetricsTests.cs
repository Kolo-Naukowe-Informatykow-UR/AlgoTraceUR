using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Reporting;

namespace ToolCallingSandbox.Tests;

// metrics on synthetic runs and a report run in a temporary folder
public sealed class MetricsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tcs-tests-" + Guid.NewGuid().ToString("N"));

    public MetricsTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(5, 10, 0.2366, 0.7634)]
    [InlineData(0, 10, 0.0, 0.2775)]
    [InlineData(10, 10, 0.7225, 1.0)]
    public void WilsonIntervalMatchesKnownValues(int successes, int n, double low, double high)
    {
        var interval = Metrics.WilsonInterval(successes, n)!;

        Assert.Equal(low, interval.Low, 1e-4);
        Assert.Equal(high, interval.High, 1e-4);
        Assert.Null(Metrics.WilsonInterval(0, 0));
    }

    [Fact]
    public void QuartilesInterpolateLikeExcel()
    {
        double[] values = [7, 1, 3, 5, 9, 11];

        var quartiles = Metrics.QuartilesOf(values)!;

        Assert.Equal(3.5, quartiles.Q1, 1e-9);
        Assert.Equal(6.0, quartiles.Median, 1e-9);
        Assert.Equal(8.5, quartiles.Q3, 1e-9);
        Assert.Equal(1, quartiles.Min);
        Assert.Equal(11, quartiles.Max);
        Assert.Equal(4.0, Metrics.Quantile([4.0], 0.25));
        Assert.Null(Metrics.QuartilesOf([]));
    }

    [Fact]
    public void GroupKeepsProviderErrorsOutOfN()
    {
        List<RunRecord> runs =
        [
            Run("a", success: true, calls: 10, reference: 5),
            Run("b", success: false, endReason: EndReasons.CallBudget, calls: 20),
            Run("c", success: false, endReason: EndReasons.ProviderError, calls: 3),
            Run("d", success: true, calls: 15, reference: 5)
        ];

        var group = Assert.Single(Metrics.Groups(runs));

        Assert.Equal(3, group.N);
        Assert.Equal(2, group.Successes);
        Assert.Equal(1, group.ProviderErrors);
        Assert.Equal(2.0 / 3, group.Rate!.Value, 1e-9);
        Assert.Equal(1.0 / 3, group.BudgetStops!.Value, 1e-9);
        Assert.Equal(2.5, group.CallsEfficiency!.Median, 1e-9);
        Assert.Equal(1, group.EndReasonCounts[EndReasons.ProviderError]);
    }

    [Fact]
    public void RecoveryAndInvalidShareArePooled()
    {
        List<RunRecord> runs =
        [
            Run("a", calls: 10, validation: 1, binding: 1, errorEvents: 2, recovered: 2),
            Run("b", calls: 30, unknown: 2, validation: 2, errorEvents: 6, recovered: 0),
            Run("c", calls: 5, requests: 5)
        ];

        var group = Assert.Single(Metrics.Groups(runs));

        Assert.Equal(6.0 / 45, group.InvalidShare!.Value, 1e-9);
        Assert.Equal(3.0 / 45, group.ValidationShare!.Value, 1e-9);
        Assert.Equal(1.0 / 45, group.BindingShare!.Value, 1e-9);
        Assert.Equal(2.0 / 45, group.UnknownShare!.Value, 1e-9);
        Assert.Equal(2.0 / 8, group.Recovery!.Value, 1e-9);
        Assert.Equal(45.0 / 25, group.CallsPerResponse!.Value, 1e-9);
    }

    [Fact]
    public void FaultsCompareWithFaultFreeBaselineOfAnyExperiment()
    {
        List<RunRecord> runs =
        [
            Run("a", faultRate: 0, success: true, experiment: "x"),
            Run("b", faultRate: 0, success: false, experiment: "x"),
            Run("c", faultRate: 0.1, success: true, injected: 1, experiment: "y"),
            Run("d", faultRate: 0.1, success: false, injected: 2, experiment: "y"),
            Run("e", faultRate: 0.1, success: false, injected: 0, experiment: "y")
        ];

        var row = Assert.Single(Metrics.Faults(runs));

        Assert.Equal(2, row.RunsWithFaults);
        Assert.Equal(1, row.Successes);
        Assert.Equal(0.5, row.Rate!.Value, 1e-9);
        Assert.Equal(0.5, row.BaselineRate!.Value, 1e-9);
    }

    [Fact]
    public void CsvWriterQuotesSpecialFields()
    {
        Assert.Equal("a,\"b,c\",\"d\"\"e\",\"f\ng\"", CsvWriter.Line(["a", "b,c", "d\"e", "f\ng"]));
    }

    [Fact]
    public void ReportWritesRunsTablesAndCharts()
    {
        var folder = Path.Combine(_root, "experiment");
        var store = new RunStore(folder);
        Directory.CreateDirectory(store.RunsFolder);
        File.Copy(Path.Combine(RepositoryRoot(), "plans", "offline.json"), store.PlanPath);

        var number = 0;
        foreach (var model in new[] { "m1", "m2" })
        {
            foreach (var size in new[] { 3, 5 })
            {
                foreach (var rate in new[] { 0.0, 0.1 })
                {
                    for (var i = 0; i < 2; i++)
                    {
                        number++;
                        store.Save(Run($"run-{number}", model: model, size: size, faultRate: rate, success: i == 0, injected: rate > 0 ? 1 : 0, calls: 8 + i));
                    }
                }
            }
        }

        var output = new StringWriter();
        Assert.Equal(ExitCodes.Done, ReportGenerator.Run(folder, output));

        var report = Path.Combine(folder, "report");
        var expected = new List<string> { Path.Combine(folder, "runs.csv") };
        foreach (var name in new[] { "summary", "efficiency", "end-reasons", "faults" })
        {
            expected.Add(Path.Combine(report, name + ".csv"));
            expected.Add(Path.Combine(report, name + ".md"));
        }

        expected.AddRange(new[] { "success-vs-size-search", "efficiency-search", "faults-search" }.Select(name => Path.Combine(report, name + ".png")));
        Assert.All(expected, path => Assert.True(File.Exists(path) && new FileInfo(path).Length > 0, path));
        Assert.Equal(1 + number, File.ReadAllLines(Path.Combine(folder, "runs.csv")).Length);
        Assert.Contains($"{expected.Count} files written", output.ToString());
    }

    [Fact]
    public void ReportNeedsRunsFolderAndPlan()
    {
        Assert.Equal(ExitCodes.BadOptions, ReportGenerator.Run(_root, new StringWriter()));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ToolCallingSandbox.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("ToolCallingSandbox.slnx not found");
    }

    private static RunRecord Run(
        string id,
        string experiment = "e",
        string model = "m",
        string family = "search",
        int size = 4,
        double faultRate = 0,
        bool success = true,
        string endReason = EndReasons.Finished,
        int calls = 10,
        int reference = 5,
        int validation = 0,
        int binding = 0,
        int unknown = 0,
        int injected = 0,
        int errorEvents = 0,
        int recovered = 0,
        int requests = 10) =>
        new(
            new RunSpec(id, experiment, model, model + "-id", family, size, 1, faultRate, "inst"),
            DateTimeOffset.UnixEpoch,
            null,
            success,
            endReason,
            success,
            "",
            calls,
            validation,
            new Dictionary<string, int>(),
            binding,
            unknown,
            injected,
            0,
            0,
            errorEvents,
            recovered,
            null,
            requests,
            requests,
            100,
            20,
            0,
            0,
            1.5,
            1.0,
            0.5,
            100,
            reference,
            null,
            50,
            null,
            null,
            [],
            []);
}
