using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// fault-injection.md sections 3-4: the c-th valid call (done and rejected calls not counted) fails;
// persistent: the next valid calls of the same tool fail too, fault_length calls in total
public sealed class FaultSchedule(FaultPlan? plan)
{
    private int _validCalls;
    private string? _tool;
    private int _left;
    private int _index;

    // injected_fault for this valid call, or null when it runs
    public JsonObject? Next(string tool)
    {
        if (plan is null)
        {
            return null;
        }

        _validCalls++;
        if (_tool is null && _validCalls == plan.FaultPosition)
        {
            (_tool, _left, _index) = (tool, plan.FaultLength - 1, 1);
            return Fault();
        }

        if (_left > 0 && tool == _tool)
        {
            (_left, _index) = (_left - 1, _index + 1);
            return Fault();
        }

        return null;
    }

    private JsonObject Fault() => new() { ["type"] = plan!.FaultType, ["event_index"] = _index };
}
