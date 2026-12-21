using Microsoft.Extensions.AI;

namespace ToolCallingSandbox.Agent;

public sealed class InjectedFaultException(string message) : Exception(message);

// makes a tool fail on purpose: half of the faults throw, half hang longer than the call timeout.
// one random source per run, drawn in the order of the calls, so a run repeats exactly
public sealed class FaultInjectingFunction(AIFunction innerFunction, double faultRate, Random random, TimeSpan faultDelay)
    : DelegatingAIFunction(innerFunction)
{
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (random.NextDouble() < faultRate)
        {
            if (random.NextDouble() < 0.5)
            {
                throw new InjectedFaultException("tool unavailable (injected)");
            }

            await Task.Delay(faultDelay, cancellationToken);
        }

        return await base.InvokeCoreAsync(arguments, cancellationToken);
    }
}
