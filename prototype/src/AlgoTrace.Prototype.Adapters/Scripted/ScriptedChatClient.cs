using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AlgoTrace.Prototype.Adapters;

// a model without network for offline runs and tests: it reads the task from the tools and the first user message,
// plays a correct algorithm over the tool results of the history and makes one call per turn; after an error it
// sends the same call again
public sealed partial class ScriptedChatClient(
    ModelEntry model, AdapterRetryOptions retry, AdapterRunContext run, AdapterHooks? hooks = null)
    : ProviderChatClient(model, retry, run, hooks)
{
    public const string Name = "scripted";

    // the names of a tool in every prompt variant (protocol prompts.md section 10)
    static readonly Dictionary<string, string> Roles = new(StringComparer.Ordinal)
    {
        ["compare"] = "compare",
        ["check_pair"] = "compare",
        ["swap"] = "swap",
        ["exchange"] = "swap",
        ["move"] = "move",
        ["move_disk"] = "move",
        ["read"] = "read",
        ["get_value"] = "read",
        ["done"] = "done",
        ["finish"] = "done",
    };

    public override JsonObject SettingsSent => [];

    public override bool StrictToolsSent => false;

    protected override Task<ChatResponse> SendAttemptAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, int requestNumber, CancellationToken cancellationToken)
    {
        var names = ProviderJson.Tools(options).Select(t => t.Name).ToList();
        var byRole = names.Where(Roles.ContainsKey).GroupBy(n => Roles[n]).ToDictionary(g => g.Key, g => g.First());
        var task = messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";
        var (algorithm, approach) = Plan(byRole, task);
        var step = Next(algorithm, messages);
        var name = byRole.GetValueOrDefault(step.Role) ?? step.Role;
        var argumentsRaw = step.Arguments.ToJsonString();
        var contents = new List<AIContent>();
        var announce = !messages.Any(m => m.Role == ChatRole.Assistant) &&
                       task.Contains("approach you will use", StringComparison.Ordinal);
        if (announce)
        {
            contents.Add(new TextContent(approach));
        }

        contents.Add(new FunctionCallContent(CallId(null, requestNumber, 0), name, ProviderJson.Arguments(argumentsRaw))
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.ArgumentsRaw] = argumentsRaw },
        });
        var input = 50 + (messages.Sum(m => Length(m)) / 4);
        var output = 12 + (announce ? approach.Length / 4 : 0);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            ModelId = Name,
            ResponseId = $"{Name}-{requestNumber}",
            FinishReason = new ChatFinishReason("tool_call"),
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output },
            AdditionalProperties = new AdditionalPropertiesDictionary { [AdapterKeys.FinishReasonRaw] = "tool_call" },
        });
    }

    static (IEnumerable<ScriptedStep> Algorithm, string Approach) Plan(Dictionary<string, string> byRole, string task)
    {
        if (byRole.ContainsKey("compare"))
        {
            return (ScriptedAlgorithms.Sort(Number(LastIndex(), task, "the size") + 1),
                "I will use bubble sort, comparing neighbours and swapping them when they are out of order.");
        }

        if (byRole.ContainsKey("move"))
        {
            return (ScriptedAlgorithms.Hanoi(Number(Disks(), task, "the number of disks")),
                "I will use the recursive solution: move n-1 disks aside, the largest disk to the goal, then n-1 disks on top.");
        }

        if (byRole.ContainsKey("read"))
        {
            return (ScriptedAlgorithms.Search(Number(LastIndex(), task, "the size") + 1, Number(Target(), task, "the target")),
                "I will use binary search, halving the range of positions after each read.");
        }

        throw new InvalidOperationException("the scripted model knows no task with these tools: " + string.Join(", ", byRole.Values));
    }

    // replays the algorithm over the executed calls of the history; a rejected call is skipped, so the algorithm
    // asks for it again
    static ScriptedStep Next(IEnumerable<ScriptedStep> algorithm, IReadOnlyList<ChatMessage> messages)
    {
        var results = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Where(r => !Rejected(r))
            .GroupBy(r => r.CallId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => ResultText(g.Last()), StringComparer.Ordinal);
        using var steps = algorithm.GetEnumerator();
        foreach (var call in messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
        {
            if (!results.TryGetValue(call.CallId, out var result))
            {
                continue;
            }

            if (!steps.MoveNext())
            {
                break;
            }

            steps.Current.Result = result;
        }

        return steps.MoveNext() ? steps.Current : new ScriptedStep("done", []);
    }

    // a call the environment did not execute: a validation error or an injected fault
    static bool Rejected(FunctionResultContent result) =>
        result.AdditionalProperties?.TryGetValue(AdapterKeys.IsError, out var flag) == true && flag is true ||
        ResultText(result).StartsWith("Error:", StringComparison.Ordinal);

    static int Number(Regex pattern, string task, string what) =>
        pattern.Match(task) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : throw new InvalidOperationException($"the scripted model finds no {what} in the task text");

    static int Length(ChatMessage message) => message.Contents.Sum(c => c switch
    {
        TextContent text => text.Text.Length,
        FunctionResultContent result => ResultText(result).Length,
        FunctionCallContent call => call.Name.Length + 8,
        _ => 0,
    });

    [GeneratedRegex(@"\b0 to (\d+)")]
    private static partial Regex LastIndex();

    [GeneratedRegex(@"(\d+) disks")]
    private static partial Regex Disks();

    [GeneratedRegex(@"the number (-?\d+)")]
    private static partial Regex Target();
}
