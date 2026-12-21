using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Agent;

// a call the loop really executed, as the function middleware saw it
public sealed record ExecutedCall(
    FunctionCallContent Content,
    int Iteration,
    int Index,
    string Outcome,
    string? ErrorCategory,
    string? Result,
    bool StateChanged,
    double DurationMs);

// agent function middleware: times and classifies every tool call, enforces the call timeout and
// the call budget, and ends the loop right after a successful final tool
public sealed class CallRecorder(
    TaskEnvironment environment,
    RunClock clock,
    int callBudget,
    TimeSpan callTimeout)
{
    private readonly List<ExecutedCall> _calls = [];

    public IReadOnlyList<ExecutedCall> Calls => _calls;

    public bool FinalToolSucceeded { get; private set; }

    public bool BudgetReached { get; private set; }

    public bool LastCallFailed => _calls.Count > 0 && _calls[^1].Outcome is CallOutcomes.BindingError or CallOutcomes.InjectedFault or CallOutcomes.InjectedTimeout;

    public async ValueTask<object?> InvokeAsync(
        AIAgent agent,
        FunctionInvocationContext context,
        Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next,
        CancellationToken cancellationToken)
    {
        var changesBefore = environment.StateChanges;
        using var callSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        callSource.CancelAfter(callTimeout);
        var stopwatch = Stopwatch.StartNew();
        object? result = null;
        Exception? failure = null;
        string outcome;
        string? category = null;
        try
        {
            result = await next(context, callSource.Token);
            var text = result?.ToString();
            if (text is not null && text.StartsWith("error:", StringComparison.Ordinal))
            {
                outcome = CallOutcomes.ValidationError;
                category = text.Split(':', 3)[1].Trim();
            }
            else
            {
                outcome = CallOutcomes.Ok;
            }
        }
        catch (InjectedFaultException exception)
        {
            outcome = CallOutcomes.InjectedFault;
            failure = exception;
        }
        catch (OperationCanceledException) when (callSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // never let the cancellation out: the loop would take it as a cancelled run
            outcome = CallOutcomes.InjectedTimeout;
            failure = new TimeoutException($"tool call exceeded {callTimeout.TotalSeconds:0.#} s");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // argument binding fails inside the function before the tool runs
            outcome = CallOutcomes.BindingError;
            failure = exception;
        }
        finally
        {
            stopwatch.Stop();
            clock.Add(stopwatch.Elapsed);
        }

        _calls.Add(new ExecutedCall(
            context.CallContent,
            context.Iteration,
            context.FunctionCallIndex,
            outcome,
            category,
            failure is null ? result?.ToString() : $"{failure.GetType().Name}: {failure.Message}",
            environment.StateChanges != changesBefore,
            Math.Round(stopwatch.Elapsed.TotalMilliseconds, 2)));

        if (outcome == CallOutcomes.Ok && context.Function.Name == environment.FinalToolName)
        {
            // no extra request for a closing text
            FinalToolSucceeded = true;
            context.Terminate = true;
        }
        else if (_calls.Count >= callBudget)
        {
            BudgetReached = true;
            context.Terminate = true;
        }

        if (failure is not null)
        {
            // the loop turns it into an error result for the model and counts consecutive errors
            throw failure;
        }

        return result;
    }
}
