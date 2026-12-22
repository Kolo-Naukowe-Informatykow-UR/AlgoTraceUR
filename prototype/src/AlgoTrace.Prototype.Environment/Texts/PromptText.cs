using System.Globalization;
using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.Environment;

// texts for the model (protocol prompts.md section 1): sent as written, only four variables are filled in
public static partial class PromptText
{
    // a text file of the repository: utf-8 without bom, lf, one final lf that is not part of the text
    public static string FromFile(string content)
    {
        if (content.StartsWith('\uFEFF'))
        {
            throw new FormatException("a text for the model starts with a byte order mark");
        }

        if (content.Contains('\r'))
        {
            throw new FormatException("a text for the model has a carriage return; only lf is allowed");
        }

        return content.EndsWith('\n') ? content[..^1] : content;
    }

    // {N} and {last_index} for sort and search, {target} for search, {n} for hanoi
    public static string Fill(string template, string task, int n, long? target = null)
    {
        var values = task switch
        {
            TaskFamilies.Sort => new Dictionary<string, string> { ["N"] = Text(n), ["last_index"] = Text(n - 1) },
            TaskFamilies.Search => new Dictionary<string, string>
            {
                ["N"] = Text(n),
                ["last_index"] = Text(n - 1),
                ["target"] = target is { } t ? Text(t) : throw new ArgumentException("search needs a target"),
            },
            TaskFamilies.Hanoi => new Dictionary<string, string> { ["n"] = Text(n) },
            _ => throw new ArgumentException($"unknown task {task}"),
        };
        return Variable().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value)
            ? value
            : throw new ArgumentException($"{{{m.Groups[1].Value}}} has no value in the task {task}"));
    }

    // prompt.sha256 of run_start: the system prompt and the task description after filling in
    public static string Sha256(string system, string task) => CanonicalJson.Sha256Hex(system + "\n\n" + task);

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\{(N|last_index|n|target)\}")]
    private static partial Regex Variable();
}
