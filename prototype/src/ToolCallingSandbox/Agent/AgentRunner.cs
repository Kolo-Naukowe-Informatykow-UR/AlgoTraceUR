using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Agent;

// one run: a fresh environment, a fresh agent and one RunAsync call
public static class AgentRunner
{
    private const int MaxFinalTextLength = 2000;

    public static async Task<RunRecord> RunAsync(
        RunSpec spec,
        TaskInstance instance,
        ModelSpec model,
        RunLimits limits,
        Pacer pacer,
        CancellationToken cancellationToken,
        Func<ModelSpec, TaskInstance, IChatClient>? clientFactory = null,
        IRunObserver? observer = null)
    {
        var environment = TaskEnvironment.Create(instance);
        var clock = new RunClock(TimeSpan.FromMinutes(limits.ActiveRunMinutes));
        var recorder = new CallRecorder(environment, clock, instance.CallBudget, TimeSpan.FromMilliseconds(limits.CallTimeoutMs), observer);
        var tools = environment.CreateTools();
        if (spec.FaultRate > 0)
        {
            var faults = new Random(unchecked((int)StableHash.Fnv1a(spec.RunId + ":faults")));
            var delay = TimeSpan.FromMilliseconds(limits.FaultDelayMs);
            tools = [.. tools.Cast<AIFunction>().Select(tool => (AITool)new FaultInjectingFunction(tool, spec.FaultRate, faults, delay))];
        }

        MeteringChatClient? meter = null;
        using var provider = (clientFactory ?? ModelGateway.Create)(model, instance);

        // chat pipeline, outermost first: function invocation loop -> metering -> provider;
        // the call recorder is agent function middleware around every tool call
        AIAgent agent = provider
            .AsBuilder()
            .UseFunctionInvocation(configure: loop =>
            {
                loop.MaximumIterationsPerRequest = instance.CallBudget + 1;
                loop.MaximumConsecutiveErrorsPerRequest = limits.MaxConsecutiveErrors;
                loop.AllowConcurrentInvocation = false;
                loop.IncludeDetailedErrors = true;
            })
            .Use(inner => meter = new MeteringChatClient(inner, model, clock, pacer, observer))
            .BuildAIAgent(new ChatClientAgentOptions
            {
                Name = instance.Family,
                ChatOptions = new ChatOptions { Instructions = Prompts.Instructions(instance), Tools = tools },
            })
            .AsBuilder()
            .Use(recorder.InvokeAsync)
            .Build();

        using var wallSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wallSource.CancelAfter(TimeSpan.FromMinutes(limits.WallRunMinutes));
        var startedAt = DateTimeOffset.Now;
        var wall = Stopwatch.StartNew();
        AgentResponse? response = null;
        string? endReason = null;
        string? error = null;
        try
        {
            response = await agent.RunAsync(Prompts.TaskPrompt(instance), cancellationToken: wallSource.Token);
        }
        catch (ProviderException exception)
        {
            endReason = EndReasons.ProviderError;
            error = exception.Message;
        }
        catch (RunTimeoutException exception)
        {
            endReason = EndReasons.RunTimeout;
            error = exception.Message;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            endReason = EndReasons.RunTimeout;
            error = $"wall time over the limit of {limits.WallRunMinutes} min";
        }
        catch (Exception exception) when (exception is InjectedFaultException or TimeoutException || recorder.LastCallFailed)
        {
            endReason = EndReasons.ConsecutiveErrors;
            error = $"{exception.GetType().Name}: {exception.Message}";
        }

        wall.Stop();

        var requests = meter?.Requests ?? [];
        var calls = MergeCalls(meter?.ReturnedCalls ?? [], recorder.Calls, tools);
        endReason ??= recorder.FinalToolSucceeded
            ? environment.FinalToolName == "answer" ? EndReasons.Answered : EndReasons.Finished
            : recorder.BudgetReached ? EndReasons.CallBudget
            : requests.Count > 0 && requests[^1].ToolsOffered == 0 ? EndReasons.RoundLimit
            : EndReasons.TextAnswer;

        var executed = calls.Where(call => call.Outcome != CallOutcomes.NotExecuted).ToList();
        var errorEvents = 0;
        var recovered = 0;
        for (var i = 0; i < executed.Count; i++)
        {
            if (CallOutcomes.Errors.Contains(executed[i].Outcome))
            {
                errorEvents++;
                if (i + 1 < executed.Count && executed[i + 1].Outcome == CallOutcomes.Ok)
                {
                    recovered++;
                }
            }
        }

        int Count(string outcome) => calls.Count(call => call.Outcome == outcome);
        long Sum(Func<ModelRequestRecord, long?> pick) => requests.Sum(request => pick(request) ?? 0);
        var latencies = requests.Where(request => request.FinishReason is not null || request.ModelId is not null)
            .Select(request => request.LatencyMs).Order().ToList();
        var finalText = response?.Text;
        if (finalText is { Length: > MaxFinalTextLength })
        {
            finalText = finalText[..MaxFinalTextLength];
        }

        return new RunRecord(
            Spec: spec,
            StartedAt: startedAt,
            ReportedModelVersion: requests.LastOrDefault(request => request.ModelId is not null)?.ModelId,
            Success: recorder.FinalToolSucceeded && environment.Verify(),
            EndReason: endReason,
            FinalToolCalled: recorder.FinalToolSucceeded,
            FinalState: environment.DescribeState(),
            Calls: calls.Count,
            ValidationErrors: Count(CallOutcomes.ValidationError),
            ValidationErrorsByCategory: calls.Where(call => call.ErrorCategory is not null)
                .GroupBy(call => call.ErrorCategory!).OrderBy(group => group.Key).ToDictionary(group => group.Key, group => group.Count()),
            BindingErrors: Count(CallOutcomes.BindingError),
            UnknownFunctions: Count(CallOutcomes.UnknownFunction),
            InjectedFaults: Count(CallOutcomes.InjectedFault),
            InjectedTimeouts: Count(CallOutcomes.InjectedTimeout),
            NotExecuted: Count(CallOutcomes.NotExecuted),
            ErrorEvents: errorEvents,
            RecoveredErrors: recovered,
            Compares: instance.Family == TaskFamilies.Sort ? calls.Count(call => call.Name == "compare" && call.Outcome == CallOutcomes.Ok) : null,
            Requests: requests.Count,
            Attempts: requests.Sum(request => request.Attempts.Count),
            InputTokens: Sum(request => request.InputTokens),
            OutputTokens: Sum(request => request.OutputTokens),
            ReasoningTokens: Sum(request => request.ReasoningTokens),
            CachedInputTokens: Sum(request => request.CachedInputTokens),
            WallTimeSeconds: Math.Round(wall.Elapsed.TotalSeconds, 2),
            ActiveTimeSeconds: Math.Round(clock.Active.TotalSeconds, 2),
            ModelTimeSeconds: Math.Round(requests.Sum(request => request.Attempts.Sum(attempt => attempt.DurationMs)) / 1000, 2),
            MedianRequestMs: latencies.Count == 0 ? 0 : Math.Round(Median(latencies), 1),
            ReferenceCalls: instance.ReferenceCalls,
            LowerBoundCompares: instance.LowerBoundCompares,
            CallBudget: instance.CallBudget,
            FinalText: finalText is null ? null : Secrets.Redact(finalText),
            Error: error is null ? null : Secrets.Redact(error),
            RequestLog: requests,
            CallLog: calls);
    }

    // every call the model returned gets a slot; the recorder fills the slots it executed
    private static List<ToolCallRecord> MergeCalls(
        IReadOnlyList<ReturnedCall> returned,
        IReadOnlyList<ExecutedCall> executed,
        IList<AITool> tools)
    {
        var toolNames = tools.Select(tool => tool.Name).ToHashSet();
        var used = new HashSet<ExecutedCall>(ReferenceEqualityComparer.Instance);
        var records = new List<ToolCallRecord>();

        ExecutedCall? Find(ReturnedCall slot) =>
            executed.FirstOrDefault(call => !used.Contains(call) && ReferenceEquals(call.Content, slot.Content))
            ?? executed.FirstOrDefault(call => !used.Contains(call) && call.Iteration == slot.Round && call.Index == slot.Position);

        foreach (var slot in returned.OrderBy(slot => slot.Round).ThenBy(slot => slot.Position))
        {
            if (Find(slot) is { } call)
            {
                used.Add(call);
                records.Add(new ToolCallRecord(records.Count + 1, slot.Round, slot.Position, slot.Name, slot.Arguments,
                    call.Outcome, call.ErrorCategory, call.Result, call.StateChanged, call.DurationMs));
            }
            else
            {
                var outcome = toolNames.Contains(slot.Name) ? CallOutcomes.NotExecuted : CallOutcomes.UnknownFunction;
                records.Add(new ToolCallRecord(records.Count + 1, slot.Round, slot.Position, slot.Name, slot.Arguments,
                    outcome, null, null, false, 0));
            }
        }

        // calls the meter did not see should not exist; keep them rather than lose them
        foreach (var call in executed.Where(call => !used.Contains(call)))
        {
            records.Add(new ToolCallRecord(records.Count + 1, call.Iteration, call.Index, call.Content.Name,
                JsonSerializer.Serialize(call.Content.Arguments), call.Outcome, call.ErrorCategory, call.Result,
                call.StateChanged, call.DurationMs));
        }

        return records;
    }

    private static double Median(List<double> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
}
