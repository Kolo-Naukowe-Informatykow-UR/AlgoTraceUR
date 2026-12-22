using System.Globalization;

namespace AlgoTrace.Prototype.Runner;

// <command> <file> [--option [value]]...
public sealed class CommandLine
{
    public const string Usage = """
        usage: algotrace <command> <file> [options]

          validate <config>   check the configuration, the instances and the prompt files (--check-keys: api keys too)
          plan <config>       list the runs in the order of the queues with their state
          run <config>        run what is pending; asks first when a model has a price (--yes: no question)
          rows <config>       check the run logs and write the results csv again
          generate <file>     write instances for trials: --series pilot|full --seed <n> --reps <n>
                              --sort <n,n> --hanoi <n,n> --search <n,n> [--fault-seed <n>]

        options of plan, run and rows
          --root <folder>     folder of the paths in the configuration (default: the repository)
          --out <folder>      folder for runs_dir and results_csv instead of the root
          --order-seed <n>    seed of the order of runs (default: from series_id)
          --max-runs <n>      stop after n runs
          --offline           a scripted model instead of the models of the configuration, no keys and no network

        exit codes: 0 done, 1 configuration or environment, 2 budget, 3 a provider stopped, 130 interrupted
        """;

    static readonly string[] Commands = ["validate", "plan", "run", "rows", "generate"];
    static readonly string[] Flags = ["--yes", "--offline", "--check-keys"];
    static readonly string[] Values =
    [
        "--root", "--out", "--order-seed", "--max-runs", "--series", "--seed", "--fault-seed", "--reps", "--sort", "--hanoi", "--search",
    ];

    readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);

    public CommandLine(IReadOnlyList<string> args)
    {
        if (args.Count < 2 || !Commands.Contains(args[0]) || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new RunnerException(Usage);
        }

        Command = args[0];
        File = args[1];
        for (var i = 2; i < args.Count; i++)
        {
            if (Flags.Contains(args[i]))
            {
                _options[args[i]] = "";
            }
            else if (Values.Contains(args[i]) && i + 1 < args.Count)
            {
                _options[args[i]] = args[++i];
            }
            else
            {
                throw new RunnerException($"unknown option or no value: {args[i]}\n\n{Usage}");
            }
        }
    }

    public string Command { get; }

    public string File { get; }

    public bool Has(string flag) => _options.ContainsKey(flag);

    public string? Text(string option) => _options.GetValueOrDefault(option);

    public T? Number<T>(string option)
        where T : struct, IParsable<T> => Text(option) is not { } text
            ? null
            : T.TryParse(text, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new RunnerException($"{option} needs a number, not {text}");

    public IReadOnlyList<int> Numbers(string option) =>
        [.. (Text(option) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t =>
            int.TryParse(t, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new RunnerException($"{option} needs numbers with commas, not {t}"))];
}
