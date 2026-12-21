using System.Globalization;
using ScottPlot;
using ToolCallingSandbox.Agent;

namespace ToolCallingSandbox.Reporting;

public static class Charts
{
    private const int Width = 800;
    private const int Height = 500;
    private static readonly double[] BarRates = [0, 0.1, 0.2];

    // returns the paths of the png files written; a chart appears only when there is data
    public static IReadOnlyList<string> Write(IReadOnlyList<RunRecord> allRuns, string folder)
    {
        var runs = allRuns.Where(run => run.EndReason != EndReasons.ProviderError).ToList();
        var files = new List<string>();
        var palette = new ScottPlot.Palettes.Category10();
        var models = runs.Select(run => run.Spec.ModelKey).Distinct().Order(StringComparer.Ordinal).ToList();
        Color ColorOf(string model) => palette.GetColor(models.IndexOf(model));

        foreach (var family in runs.Select(run => run.Spec.Family).Distinct().Order(StringComparer.Ordinal))
        {
            var familyRuns = runs.Where(run => run.Spec.Family == family).ToList();
            var clean = familyRuns.Where(run => run.Spec.FaultRate == 0).ToList();
            var name = Safe(family);

            if (clean.Count > 0)
            {
                files.Add(SuccessChart(clean, family, Path.Combine(folder, $"success-vs-size-{name}.png"), ColorOf));
            }

            if (clean.Any(run => run.Success && run.ReferenceCalls > 0))
            {
                files.Add(EfficiencyChart(clean, family, Path.Combine(folder, $"efficiency-{name}.png"), ColorOf));
            }

            if (familyRuns.Any(run => run.Spec.FaultRate > 0))
            {
                files.Add(FaultChart(familyRuns, family, Path.Combine(folder, $"faults-{name}.png")));
            }
        }

        return files;
    }

    private static string SuccessChart(List<RunRecord> clean, string family, string path, Func<string, Color> colorOf)
    {
        var plot = new Plot();
        var sizes = clean.Select(run => run.Spec.Size).Distinct().Order().ToList();
        var models = clean.Select(run => run.Spec.ModelKey).Distinct().Order(StringComparer.Ordinal).ToList();
        for (var index = 0; index < models.Count; index++)
        {
            var model = models[index];
            // sizes as categories, each model shifted a little so the intervals do not hide each other
            var offset = (index - (models.Count - 1) / 2.0) * 0.08;
            var points = clean.Where(run => run.Spec.ModelKey == model)
                .GroupBy(run => run.Spec.Size)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    var successes = group.Count(run => run.Success);
                    var interval = Metrics.WilsonInterval(successes, group.Count())!;
                    return (X: sizes.IndexOf(group.Key) + offset, Y: (double)successes / group.Count(), interval);
                })
                .ToList();
            double[] xs = [.. points.Select(p => p.X)];
            double[] ys = [.. points.Select(p => p.Y)];
            var scatter = plot.Add.Scatter(xs, ys);
            scatter.Color = colorOf(model);
            scatter.LegendText = model;
            var bars = plot.Add.ErrorBar(xs, ys, yErrors: new double[xs.Length]);
            bars.YErrorNegative = [.. points.Select(p => p.Y - p.interval.Low)];
            bars.YErrorPositive = [.. points.Select(p => p.interval.High - p.Y)];
            bars.Color = colorOf(model);
        }

        plot.Title($"Success rate vs size, {family}, no injected faults");
        plot.XLabel("Instance size");
        plot.YLabel("Success rate (Wilson 95% interval)");
        plot.Axes.Bottom.SetTicks(
            [.. Enumerable.Range(0, sizes.Count).Select(i => (double)i)],
            [.. sizes.Select(size => size.ToString(CultureInfo.InvariantCulture))]);
        plot.Axes.SetLimits(-0.5, sizes.Count - 0.5, 0, 1.05);
        plot.ShowLegend();
        plot.SavePng(path, Width, Height);
        return path;
    }

    private static string EfficiencyChart(List<RunRecord> clean, string family, string path, Func<string, Color> colorOf)
    {
        var plot = new Plot();
        var successful = clean.Where(run => run.Success && run.ReferenceCalls > 0).ToList();
        var models = successful.Select(run => run.Spec.ModelKey).Distinct().Order(StringComparer.Ordinal).ToList();
        var sizes = successful.Select(run => run.Spec.Size).Distinct().Order().ToList();
        var slot = 0.8 / models.Count;

        for (var i = 0; i < sizes.Count; i++)
        {
            for (var j = 0; j < models.Count; j++)
            {
                double[] values = [.. successful
                    .Where(run => run.Spec.Size == sizes[i] && run.Spec.ModelKey == models[j])
                    .Select(run => (double)run.Calls / run.ReferenceCalls)];
                if (values.Length == 0)
                {
                    continue;
                }

                var color = colorOf(models[j]);
                plot.Add.Box(new Box
                {
                    Position = i + (j - (models.Count - 1) / 2.0) * slot,
                    BoxMin = Metrics.Quantile(values, 0.25),
                    BoxMiddle = Metrics.Quantile(values, 0.5),
                    BoxMax = Metrics.Quantile(values, 0.75),
                    WhiskerMin = values.Min(),
                    WhiskerMax = values.Max(),
                    FillColor = color,
                    LineColor = Colors.Black,
                    LineWidth = 1,
                    Width = slot * 0.8
                });
            }
        }

        plot.Axes.Bottom.SetTicks(
            [.. Enumerable.Range(0, sizes.Count).Select(i => (double)i)],
            [.. sizes.Select(size => size.ToString(CultureInfo.InvariantCulture))]);
        plot.Legend.ManualItems.AddRange(models.Select(model => new LegendItem { LabelText = model, FillColor = colorOf(model) }));
        plot.Title($"Calls relative to reference, {family}, successful runs without faults");
        plot.XLabel("Instance size");
        plot.YLabel("Calls / reference calls");
        plot.ShowLegend();
        plot.SavePng(path, Width, Height);
        return path;
    }

    private static string FaultChart(List<RunRecord> familyRuns, string family, string path)
    {
        var plot = new Plot();
        var palette = new ScottPlot.Palettes.Category10();
        var models = familyRuns.Select(run => run.Spec.ModelKey).Distinct().Order(StringComparer.Ordinal).ToList();
        var rates = BarRates.Where(rate => familyRuns.Any(run => run.Spec.FaultRate == rate)).ToList();
        var slot = 0.8 / rates.Count;

        for (var k = 0; k < rates.Count; k++)
        {
            var bars = new List<Bar>();
            for (var j = 0; j < models.Count; j++)
            {
                // runs with a fault rate count only when a fault really hit them
                var group = familyRuns
                    .Where(run => run.Spec.ModelKey == models[j] && run.Spec.FaultRate == rates[k]
                        && (rates[k] == 0 || run.InjectedFaults + run.InjectedTimeouts > 0))
                    .ToList();
                if (group.Count > 0)
                {
                    bars.Add(new Bar
                    {
                        Position = j + (k - (rates.Count - 1) / 2.0) * slot,
                        Value = (double)group.Count(run => run.Success) / group.Count,
                        Size = slot * 0.9,
                        FillColor = palette.GetColor(k)
                    });
                }
            }

            plot.Add.Bars(bars);
            plot.Legend.ManualItems.Add(new LegendItem
            {
                LabelText = $"fault rate {rates[k].ToString(CultureInfo.InvariantCulture)}",
                FillColor = palette.GetColor(k)
            });
        }

        plot.Axes.Bottom.SetTicks(
            [.. Enumerable.Range(0, models.Count).Select(i => (double)i)],
            [.. models]);
        plot.Title($"Success rate under injected faults, {family}");
        plot.XLabel("Model");
        plot.YLabel("Success rate");
        plot.Axes.SetLimitsY(0, 1.05);
        plot.ShowLegend();
        plot.SavePng(path, Width, Height);
        return path;
    }

    private static string Safe(string text) =>
        string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
