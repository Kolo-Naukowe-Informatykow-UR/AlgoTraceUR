using System.Reflection;

namespace AlgoTrace.Prototype.Adapters.Tests;

// adapters know providers and IChatClient, never the environment or the runner
public sealed class ModuleBoundaryTests
{
    [Fact]
    public void Adapters_assembly_refers_to_no_environment_or_runner()
    {
        var references = Assembly.Load("AlgoTrace.Prototype.Adapters").GetReferencedAssemblies()
            .Select(a => a.Name!)
            .ToList();
        Assert.DoesNotContain("AlgoTrace.Prototype.Environment", references);
        Assert.DoesNotContain("AlgoTrace.Prototype.Runner", references);
    }
}
