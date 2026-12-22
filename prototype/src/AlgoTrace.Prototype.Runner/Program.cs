using AlgoTrace.Prototype.Runner;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // the first signal ends the current run in order, the second one ends the process
    e.Cancel = !stop.IsCancellationRequested;
    stop.Cancel();
};
return await new RunnerApp(Composition.Services()).RunAsync(args, stop.Token);
