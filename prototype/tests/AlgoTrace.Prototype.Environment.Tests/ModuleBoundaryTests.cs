using System.Reflection;

namespace AlgoTrace.Prototype.Environment.Tests;

// the environment knows only IChatClient: no adapters, runner, provider sdk or http
public sealed class ModuleBoundaryTests
{
    static readonly string[] Forbidden =
    [
        "AlgoTrace.Prototype.Adapters",
        "AlgoTrace.Prototype.Runner",
        "Microsoft.Extensions.AI",
        "Google.GenAI",
        "Anthropic",
        "System.Net.Http",
    ];

    [Fact]
    public void Environment_assembly_refers_to_no_adapter_runner_provider_or_http()
    {
        var references = Assembly.Load("AlgoTrace.Prototype.Environment").GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();
        Assert.DoesNotContain(references, Forbidden.Contains);
    }
}
