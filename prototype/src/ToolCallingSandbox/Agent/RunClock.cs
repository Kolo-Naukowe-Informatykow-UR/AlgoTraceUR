namespace ToolCallingSandbox.Agent;

// active time of one run: request attempts and tool calls, without waits
public sealed class RunClock(TimeSpan activeLimit)
{
    private long _activeTicks;

    public TimeSpan Active => TimeSpan.FromTicks(Interlocked.Read(ref _activeTicks));

    public void Add(TimeSpan elapsed) => Interlocked.Add(ref _activeTicks, elapsed.Ticks);

    public bool IsExceeded => Active > activeLimit;

    public void ThrowIfExceeded()
    {
        if (IsExceeded)
        {
            throw new RunTimeoutException($"active time {Active.TotalMinutes:F1} min is over the limit of {activeLimit.TotalMinutes:F0} min");
        }
    }
}

public sealed class RunTimeoutException(string message) : Exception(message);
