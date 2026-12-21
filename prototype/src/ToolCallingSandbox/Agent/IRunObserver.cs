using ToolCallingSandbox.Models;

namespace ToolCallingSandbox.Agent;

// live view of one run, called on the run's own flow; implementations must return quickly and never throw
public interface IRunObserver
{
    // a logical request to the model ended, with or without a response
    void OnRequest(ModelRequestRecord request);

    // an attempt failed and the next one starts after the wait
    void OnRetry(AttemptRecord attempt, TimeSpan wait);

    // a tool call was executed, with its outcome
    void OnCall(ToolCallRecord call);
}
