using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// budget of the series (steps 5 and 6): a run in flight reserves the highest cost of one run; null = no limit
public sealed class BudgetGuard(decimal? budget, decimal? upperCostPerRun, decimal alreadySpent)
{
    const decimal OverrunOfOneRun = 1.5m;

    readonly Lock _lock = new();
    readonly Dictionary<string, decimal> _inFlight = new(StringComparer.Ordinal);

    public decimal Spent { get; private set; } = alreadySpent;

    public bool TryReserve(string runId)
    {
        lock (_lock)
        {
            if (budget is { } limit && Spent + ((_inFlight.Count + 1) * (upperCostPerRun ?? 0)) > limit)
            {
                return false;
            }

            _inFlight[runId] = 0;
            return true;
        }
    }

    public ICostGuard ForRun(string runId) => new RunGuard(this, runId);

    public void Commit(string runId, decimal finalCost)
    {
        lock (_lock)
        {
            _inFlight.Remove(runId);
            Spent += finalCost;
        }
    }

    bool StopAfterTurn(string runId, decimal runCostSoFar)
    {
        lock (_lock)
        {
            _inFlight[runId] = runCostSoFar;
            return Spent + _inFlight.Values.Sum() >= budget || runCostSoFar >= OverrunOfOneRun * upperCostPerRun;
        }
    }

    sealed class RunGuard(BudgetGuard series, string runId) : ICostGuard
    {
        public bool StopAfterTurn(decimal runCostSoFar) => series.StopAfterTurn(runId, runCostSoFar);
    }
}
