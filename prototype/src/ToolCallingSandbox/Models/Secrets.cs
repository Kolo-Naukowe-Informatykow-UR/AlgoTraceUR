using System.Collections.Concurrent;

namespace ToolCallingSandbox.Models;

// api keys live only in environment variables; their values never reach a file or the console
public static class Secrets
{
    // variables whose values are masked: the default one and every one a plan names
    private static readonly ConcurrentDictionary<string, byte> KeyVariables = new() { ["GEMINI_API_KEY"] = 0 };

    public static void Protect(string variable) => KeyVariables.TryAdd(variable, 0);

    // process variable first, then the user variable (a process started earlier does not see a new user variable)
    public static string? Read(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(value))
        {
            value = Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User);
        }

        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    // replaces every protected key value with ***
    public static string Redact(string text)
    {
        foreach (var variable in KeyVariables.Keys)
        {
            foreach (var value in Values(variable))
            {
                text = text.Replace(value, "***", StringComparison.Ordinal);
            }
        }

        return text;
    }

    private static IEnumerable<string> Values(string variable)
    {
        string?[] values =
        [
            Environment.GetEnvironmentVariable(variable),
            Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User),
        ];
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value) && value.Trim().Length >= 8)
            .Select(value => value!.Trim())
            .Distinct();
    }
}
