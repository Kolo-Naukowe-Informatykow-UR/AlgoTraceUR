using System.Globalization;
using System.Text;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Experiments;

namespace ToolCallingSandbox.Reporting;

public sealed record ReportTable(string Name, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows);

public static class ReportGenerator
{
    private static readonly string[] RunHeaders =
    [
        "runId", "experiment", "model", "family", "size", "repetition", "faultRate", "success", "endReason", "calls",
        "validationErrors", "bindingErrors", "unknownFunctions", "injectedFaults", "injectedTimeouts", "notExecuted",
        "errorEvents", "recoveredErrors", "compares", "requests", "attempts", "inputTokens", "outputTokens",
        "reasoningTokens", "cachedInputTokens", "wallSeconds", "activeSeconds", "medianRequestMs", "referenceCalls",
        "lowerBoundCompares", "callBudget", "modelVersion"
    ];

    public static int Run(string folder, TextWriter output)
    {
        var store = new RunStore(folder);
        if (!Directory.Exists(store.RunsFolder) || !File.Exists(store.PlanPath))
        {
            output.WriteLine($"{store.Folder} has no runs folder or no plan.json");
            return ExitCodes.BadOptions;
        }

        var runs = store.LoadRuns();
        var written = 0;
        void Done(string path)
        {
            output.WriteLine($"wrote {path} ({new FileInfo(path).Length} bytes)");
            written++;
        }

        var runsPath = Path.Combine(store.Folder, "runs.csv");
        CsvWriter.Write(runsPath, RunHeaders, runs.Select(RunRow));
        Done(runsPath);

        var reportFolder = Path.Combine(store.Folder, "report");
        Directory.CreateDirectory(reportFolder);
        var groups = Metrics.Groups(runs);
        foreach (var table in new[] { Summary(groups), Efficiency(groups), EndReasonTable(groups), FaultTable(Metrics.Faults(runs)) })
        {
            var csvPath = Path.Combine(reportFolder, table.Name + ".csv");
            CsvWriter.Write(csvPath, table.Headers, table.Rows);
            Done(csvPath);
            var markdownPath = Path.Combine(reportFolder, table.Name + ".md");
            File.WriteAllText(markdownPath, Markdown(table), new UTF8Encoding(false));
            Done(markdownPath);
        }

        foreach (var chart in Charts.Write(runs, reportFolder))
        {
            Done(chart);
        }

        output.WriteLine($"{written} files written");
        return ExitCodes.Done;
    }

    public static string Number(double value, string format = "F3") => value.ToString(format, CultureInfo.InvariantCulture);

    public static string Number(double? value, string format = "F3") => value is { } v ? Number(v, format) : "";

    private static IReadOnlyList<string> RunRow(RunRecord run) =>
    [
        run.Spec.RunId,
        run.Spec.Experiment,
        run.Spec.ModelKey,
        run.Spec.Family,
        Text(run.Spec.Size),
        Text(run.Spec.Repetition),
        Number(run.Spec.FaultRate, "R"),
        run.Success ? "true" : "false",
        run.EndReason,
        Text(run.Calls),
        Text(run.ValidationErrors),
        Text(run.BindingErrors),
        Text(run.UnknownFunctions),
        Text(run.InjectedFaults),
        Text(run.InjectedTimeouts),
        Text(run.NotExecuted),
        Text(run.ErrorEvents),
        Text(run.RecoveredErrors),
        run.Compares is { } compares ? Text(compares) : "",
        Text(run.Requests),
        Text(run.Attempts),
        Text(run.InputTokens),
        Text(run.OutputTokens),
        Text(run.ReasoningTokens),
        Text(run.CachedInputTokens),
        Number(run.WallTimeSeconds, "R"),
        Number(run.ActiveTimeSeconds, "R"),
        Number(run.MedianRequestMs, "R"),
        Text(run.ReferenceCalls),
        run.LowerBoundCompares is { } bound ? Text(bound) : "",
        Text(run.CallBudget),
        run.ReportedModelVersion ?? ""
    ];

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static List<string> KeyCells(GroupKey key) =>
        [key.Experiment, key.Model, key.Family, Text(key.Size), Number(key.FaultRate, "R")];

    private static readonly string[] KeyHeaders = ["experiment", "model", "family", "size", "faultRate"];

    private static ReportTable Summary(IReadOnlyList<GroupMetrics> groups) =>
        new("summary",
            [.. KeyHeaders, "n", "successes", "rate", "wilsonLow", "wilsonHigh", "providerErrors", "medianCallEfficiency",
                "invalidShare", "recovery", "budgetStops", "meanRequests", "callsPerResponse", "meanInputTokens",
                "meanOutputTokens", "medianRequestMs"],
            [.. groups.Select(g => (IReadOnlyList<string>)
            [
                .. KeyCells(g.Key),
                Text(g.N),
                Text(g.Successes),
                Number(g.Rate),
                Number(g.Wilson?.Low),
                Number(g.Wilson?.High),
                Text(g.ProviderErrors),
                Number(g.CallsEfficiency?.Median),
                Number(g.InvalidShare),
                Number(g.Recovery),
                Number(g.BudgetStops),
                Number(g.MeanRequests, "F2"),
                Number(g.CallsPerResponse, "F2"),
                Number(g.MeanInputTokens, "F0"),
                Number(g.MeanOutputTokens, "F0"),
                Number(g.MedianRequestMs, "F0")
            ])]);

    private static ReportTable Efficiency(IReadOnlyList<GroupMetrics> groups) =>
        new("efficiency",
            [.. KeyHeaders, "successfulRuns", "callsMedian", "callsQ1", "callsQ3", "comparesMedian", "comparesQ1", "comparesQ3"],
            [.. groups.Where(g => g.CallsEfficiency is not null).Select(g => (IReadOnlyList<string>)
            [
                .. KeyCells(g.Key),
                Text(g.EfficiencyRuns),
                Number(g.CallsEfficiency?.Median),
                Number(g.CallsEfficiency?.Q1),
                Number(g.CallsEfficiency?.Q3),
                Number(g.CompareEfficiency?.Median),
                Number(g.CompareEfficiency?.Q1),
                Number(g.CompareEfficiency?.Q3)
            ])]);

    private static ReportTable EndReasonTable(IReadOnlyList<GroupMetrics> groups)
    {
        var reasons = groups.SelectMany(g => g.EndReasonCounts.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
        return new ReportTable("end-reasons",
            [.. KeyHeaders, .. reasons],
            [.. groups.Select(g => (IReadOnlyList<string>)
                [.. KeyCells(g.Key), .. reasons.Select(reason => Text(g.EndReasonCounts.GetValueOrDefault(reason)))])]);
    }

    private static ReportTable FaultTable(IReadOnlyList<FaultRow> rows) =>
        new("faults",
            ["model", "family", "size", "faultRate", "runsWithFaults", "successes", "rate", "wilsonLow", "wilsonHigh", "baselineRate"],
            [.. rows.Select(r => (IReadOnlyList<string>)
            [
                r.Model,
                r.Family,
                Text(r.Size),
                Number(r.FaultRate, "R"),
                Text(r.RunsWithFaults),
                Text(r.Successes),
                Number(r.Rate),
                Number(r.Wilson?.Low),
                Number(r.Wilson?.High),
                Number(r.BaselineRate)
            ])]);

    private static string Markdown(ReportTable table)
    {
        var text = new StringBuilder();
        string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells.Select(cell => cell.Replace("|", "\\|"))) + " |\n";
        text.Append(Row(table.Headers));
        text.Append(Row(table.Headers.Select(_ => "---")));
        foreach (var row in table.Rows)
        {
            text.Append(Row(row));
        }

        return text.ToString();
    }
}
