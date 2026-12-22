using System.Globalization;

namespace AlgoTrace.Prototype.Runner;

public enum CellState
{
    Pending,
    Interrupted,
    Done,
}

// the next run of a cell; for a done cell its last attempt
public sealed record CellStatus(CellState State, int Attempt);

// the folder of run logs is the whole state of a series (step 3), there is no other file
public sealed class RunStore(string runsDir)
{
    const string LogSuffix = ".jsonl";
    const string PartialSuffix = ".jsonl.partial";
    const string RawSuffix = ".raw.jsonl";

    readonly Dictionary<string, RunLog> _closed = new(StringComparer.Ordinal);

    string InterruptedDir => Path.Combine(runsDir, "interrupted");

    public string PartialPath(string runId) => Path.Combine(runsDir, runId + PartialSuffix);

    public string RawPath(string runId) => Path.Combine(runsDir, runId + RawSuffix);

    string LogPath(string runId) => Path.Combine(runsDir, runId + LogSuffix);

    // one process per folder; the lock goes with the process
    public FileStream Lock()
    {
        Directory.CreateDirectory(runsDir);
        try
        {
            return new FileStream(Path.Combine(runsDir, ".runner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RunnerException("another runner works on this runs_dir");
        }
    }

    // the log of a finished run, null for one that is missing or was interrupted
    public RunLog? Closed(string runId)
    {
        if (!_closed.TryGetValue(runId, out var log))
        {
            log = File.Exists(LogPath(runId)) && RunLog.Read(LogPath(runId)) is { Closed: true } read ? read : null;
            if (log is not null)
            {
                _closed[runId] = log;
            }
        }

        return log;
    }

    // logs of the finished attempts of a cell, in their order
    public IEnumerable<RunLog> Attempts(SeriesPlan plan, Cell cell)
    {
        for (var attempt = 1; Closed(plan.RunId(cell, attempt)) is { } log; attempt++)
        {
            yield return log;
        }
    }

    public CellStatus Status(SeriesPlan plan, Cell cell)
    {
        var attempts = Attempts(plan, cell).ToList();
        if (attempts.Count > 0 && attempts[^1].SupersededBy is null)
        {
            return new CellStatus(CellState.Done, attempts.Count);
        }

        var next = attempts.Count + 1;
        var runId = plan.RunId(cell, next);
        var started = File.Exists(PartialPath(runId)) || File.Exists(LogPath(runId));
        return new CellStatus(started ? CellState.Interrupted : CellState.Pending, next);
    }

    // the finished run gets its final name
    public RunLog Close(string runId)
    {
        AtomicFile.Move(PartialPath(runId), LogPath(runId), overwrite: false);
        _closed.Remove(runId);
        return Closed(runId) ?? throw new RunnerException($"{runId}: the log has no run_end");
    }

    // an interrupted run is kept for diagnosis and starts again under the same run_id
    public void SetAside(string runId, DateTimeOffset now)
    {
        _closed.Remove(runId);
        foreach (var path in new[] { PartialPath(runId), LogPath(runId) }.Where(File.Exists))
        {
            Directory.CreateDirectory(InterruptedDir);
            var name = InterruptedName(runId, now);
            AtomicFile.Move(path, name + LogSuffix, overwrite: false);
            if (File.Exists(RawPath(runId)))
            {
                AtomicFile.Move(RawPath(runId), name + RawSuffix, overwrite: false);
            }
        }
    }

    string InterruptedName(string runId, DateTimeOffset now)
    {
        for (; ; now = now.AddMilliseconds(1))
        {
            var time = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
            var name = Path.Combine(InterruptedDir, $"{runId}.{time}");
            if (!File.Exists(name + LogSuffix))
            {
                return name;
            }
        }
    }

    // step 4: finished, unfinished and interrupted runs of the cells
    public decimal AlreadySpent(SeriesPlan plan) => RunIdsOf(plan)
        .Sum(id => (Closed(id)?.Cost ?? 0) + Unfinished(id).Sum(path => RunLog.Read(path)?.Cost ?? 0));

    IEnumerable<string> Unfinished(string runId)
    {
        if (File.Exists(PartialPath(runId)))
        {
            yield return PartialPath(runId);
        }

        if (Closed(runId) is null && File.Exists(LogPath(runId)))
        {
            yield return LogPath(runId);
        }

        if (Directory.Exists(InterruptedDir))
        {
            foreach (var path in Logs(InterruptedDir, runId + ".*"))
            {
                yield return path;
            }
        }
    }

    // attempts that ended plus the next one, which may have started
    IEnumerable<string> RunIdsOf(SeriesPlan plan) => plan.Cells.SelectMany(cell =>
        Enumerable.Range(1, Attempts(plan, cell).Count() + 1).Select(a => plan.RunId(cell, a)));

    // logs that belong to no run of this plan, e.g. from before a change of the configuration
    public int ForeignLogs(SeriesPlan plan)
    {
        if (!Directory.Exists(runsDir))
        {
            return 0;
        }

        var known = RunIdsOf(plan).ToHashSet(StringComparer.Ordinal);
        return Logs(runsDir, "*").Count(p => !known.Contains(Path.GetFileNameWithoutExtension(p)));
    }

    static IEnumerable<string> Logs(string folder, string name) => Directory.EnumerateFiles(folder, name + LogSuffix)
        .Where(p => !p.EndsWith(RawSuffix, StringComparison.Ordinal));
}
