using System.Xml.Linq;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// dependencies only downwards: the environment knows no providers, the adapters know no environment, the runner composes
public sealed class ProjectGraphTests
{
    const string Environment = "AlgoTrace.Prototype.Environment";
    const string Adapters = "AlgoTrace.Prototype.Adapters";
    const string Runner = "AlgoTrace.Prototype.Runner";

    [Fact]
    public void Environment_refers_to_no_other_project_and_only_to_ai_abstractions()
    {
        Assert.Empty(References(Environment, "ProjectReference"));
        Assert.Equal(["Microsoft.Extensions.AI.Abstractions"], References(Environment, "PackageReference"));
    }

    [Fact]
    public void Adapters_refer_to_no_other_project()
    {
        Assert.Empty(References(Adapters, "ProjectReference"));
    }

    [Fact]
    public void Runner_composes_the_environment_and_the_adapters()
    {
        Assert.Equal([Adapters, Environment], References(Runner, "ProjectReference"));
    }

    static List<string> References(string project, string kind)
    {
        var path = RepoRoot.Combine("prototype", "src", project, project + ".csproj");
        // a project reference is a path to a .csproj, a package reference is the package id
        return [.. XDocument.Load(path).Descendants(kind)
            .Select(e => e.Attribute("Include")!.Value)
            .Select(v => kind == "ProjectReference" ? Path.GetFileNameWithoutExtension(v) : v)
            .Order(StringComparer.Ordinal)];
    }
}
