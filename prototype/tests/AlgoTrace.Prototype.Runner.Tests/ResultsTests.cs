using System.Text.Json.Nodes;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// runner.md T9 and T10: the budget guard and the rows of the csv
public sealed class ResultsTests
{
    [Theory]
    [InlineData("17.5", 0, true)]
    [InlineData("18.5", 0, false)]
    [InlineData("15.9", 1, true)]
    [InlineData("16.1", 1, false)]
    public void T9_a_run_starts_when_the_highest_costs_fit(string spent, int inFlight, bool expected)
    {
        var guard = new BudgetGuard(20.0m, 2.0m, decimal.Parse(spent, System.Globalization.CultureInfo.InvariantCulture));
        for (var i = 0; i < inFlight; i++)
        {
            Assert.True(guard.TryReserve($"run-{i}"));
        }

        Assert.Equal(expected, guard.TryReserve("next"));
    }

    [Fact]
    public void T9_a_run_stops_at_one_and_a_half_of_its_cost_or_at_the_budget()
    {
        var run = new BudgetGuard(20.0m, 2.0m, 0).ForRun("a");
        Assert.False(run.StopAfterTurn(2.99m));
        Assert.True(run.StopAfterTurn(3.00m));
        Assert.True(new BudgetGuard(20.0m, 2.0m, 19.0m).ForRun("a").StopAfterTurn(1.0m));
        Assert.False(new BudgetGuard(null, null, 19.0m).ForRun("a").StopAfterTurn(1000m));
    }

    [Fact]
    public void T9_commit_adds_the_exact_cost()
    {
        var guard = new BudgetGuard(20.0m, 2.0m, 0);
        Assert.True(guard.TryReserve("a"));
        guard.Commit("a", 0.00345m);
        Assert.Equal(0.00345m, guard.Spent);
    }

    [Fact]
    public void T10_rows_of_the_example_logs_are_equal_byte_for_byte()
    {
        var rows = new[] { "run.bubble-sort-n5", "run.api-error-n3", "run.edge-cases-n3" }
            .Select(name => ResultsWriter.Derive(RunLog.Read(Path.Combine(RepoRoot.Examples, name + ".jsonl"))!)).ToList();
        var columns = new SchemaValidator(RepoRoot.Schemas).ResultColumns;

        Assert.Equal(File.ReadAllText(Path.Combine(RepoRoot.Examples, "results.example.csv")), ResultsWriter.ToCsv(columns, rows));
        Assert.Equal("0.00345", rows[1]["cost"]!.ToJsonString());
        Assert.False((bool)rows[1]["fault_fired"]!);
        Assert.Null(rows[0]["cost"]);
    }

    [Fact]
    public void Csv_cells_with_a_comma_a_quote_or_a_line_break_are_quoted()
    {
        var row = new JsonObject { ["a"] = "x", ["b"] = "b,c", ["c"] = "d\"e", ["d"] = "f\ng", ["e"] = null, ["f"] = 1.50m };

        Assert.Equal("a,b,c,d,e,f\nx,\"b,c\",\"d\"\"e\",\"f\ng\",,1.50\n", ResultsWriter.ToCsv(["a", "b", "c", "d", "e", "f"], [row]));
    }

    [Fact]
    public void A_log_without_its_end_is_not_closed_and_its_cut_line_is_skipped()
    {
        var folder = Directory.CreateTempSubdirectory("algotrace-log-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.jsonl");
            var lines = File.ReadAllLines(Path.Combine(RepoRoot.Examples, "run.edge-cases-n3.jsonl"));
            File.WriteAllText(path, string.Join('\n', lines[..^1]) + "\n" + lines[^1][..40]);

            var log = RunLog.Read(path)!;

            Assert.False(log.Closed);
            Assert.Equal(lines.Length - 1, log.Events.Count);
            Assert.Equal(0.00642m, log.Cost);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
