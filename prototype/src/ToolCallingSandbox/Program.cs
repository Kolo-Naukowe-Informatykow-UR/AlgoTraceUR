using System.Globalization;
using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Reporting;

const string Usage = """
    usage:
      ToolCallingSandbox generate --plan <plan.json> --out <experiment folder>
      ToolCallingSandbox run --experiment <experiment folder> [--model <key>] [--max-runs <n>]
      ToolCallingSandbox report --experiment <experiment folder>
    exit codes: 0 done, 1 unexpected error, 2 bad options or missing api key, 3 daily quota used up, 130 cancelled
    """;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    // the first ctrl+c cancels the current run cleanly, a second one kills the process
    eventArgs.Cancel = !cancellation.IsCancellationRequested;
    cancellation.Cancel();
};

try
{
    if (args.Length == 0 || !TryParseOptions(args.Skip(1).ToArray(), out var options))
    {
        Console.WriteLine(Usage);
        return ExitCodes.BadOptions;
    }

    string? Option(string name) => options.GetValueOrDefault(name);

    switch (args[0])
    {
        case "generate" when Option("plan") is { } plan && Option("out") is { } output:
            return ExperimentRunner.Generate(plan, output, Console.Out);
        case "run" when Option("experiment") is { } experiment:
            int? maxRuns = null;
            if (Option("max-runs") is { } text)
            {
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1)
                {
                    Console.WriteLine("--max-runs needs a positive number");
                    return ExitCodes.BadOptions;
                }

                maxRuns = parsed;
            }

            return await ExperimentRunner.RunAsync(experiment, Option("model"), maxRuns, Console.Out, cancellation.Token);
        case "report" when Option("experiment") is { } reportFolder:
            return ReportGenerator.Run(reportFolder, Console.Out);
        default:
            Console.WriteLine(Usage);
            return ExitCodes.BadOptions;
    }
}
catch (InvalidDataException exception)
{
    Console.WriteLine(exception.Message);
    return ExitCodes.BadOptions;
}
catch (Exception exception)
{
    Console.WriteLine($"unexpected error: {Secrets.Redact(exception.ToString())}");
    return ExitCodes.Unexpected;
}

// --name value pairs only
static bool TryParseOptions(string[] arguments, out Dictionary<string, string> options)
{
    options = [];
    for (var i = 0; i < arguments.Length; i += 2)
    {
        if (!arguments[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= arguments.Length)
        {
            return false;
        }

        options[arguments[i][2..]] = arguments[i + 1];
    }

    return true;
}
