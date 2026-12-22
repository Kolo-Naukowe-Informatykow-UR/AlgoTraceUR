using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// the one place where the bench is put together by hand: adapters from the registry, the scripted model for
// --offline, the clock, the keys and the console
public static class Composition
{
    public static RunnerServices Services() => new(
        (model, retry, run) => Adapt(ProviderRegistry.Default.Create(model, retry, run)),
        (model, retry, run) => Adapt(new ScriptedChatClient(model, retry, run)),
        ProviderRegistry.Default.Supports,
        System.Environment.GetEnvironmentVariable,
        SystemClock.Instance,
        Task.Delay,
        Console.In,
        Console.Out,
        Console.Error);

    public static RunModel Adapt(ProviderChatClient client) =>
        new(client, client.SettingsSent, client.StrictToolsSent, client.ProbeAsync);
}
