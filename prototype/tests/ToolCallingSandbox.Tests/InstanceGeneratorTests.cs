using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

public class InstanceGeneratorTests
{
    [Fact]
    public void IdFormat() =>
        Assert.Equal("sort-10-r03", InstanceGenerator.Create(1, "sort", 10, 3).InstanceId);

    [Theory]
    [InlineData("sort")]
    [InlineData("search")]
    [InlineData("hanoi")]
    public void SameArgumentsGiveEqualInstances(string family)
    {
        var a = InstanceGenerator.Create(42, family, 10, 2);
        var b = InstanceGenerator.Create(42, family, 10, 2);
        Assert.Equal(a.Seed, b.Seed);
        Assert.Equal(a.Items, b.Items);
        Assert.Equal(a.Values, b.Values);
        Assert.Equal(a.Target, b.Target);
        Assert.Equal(a.ReferenceCalls, b.ReferenceCalls);
        Assert.Equal(a.CallBudget, b.CallBudget);
    }

    [Fact]
    public void DifferentRepetitionOrPlanSeedChangesSeed()
    {
        var a = InstanceGenerator.Create(42, "sort", 10, 1);
        Assert.NotEqual(a.Seed, InstanceGenerator.Create(42, "sort", 10, 2).Seed);
        Assert.NotEqual(a.Seed, InstanceGenerator.Create(43, "sort", 10, 1).Seed);
    }

    [Fact]
    public void SeedFollowsHashRule()
    {
        var instance = InstanceGenerator.Create(5, "hanoi", 4, 0);
        Assert.Equal(unchecked((int)StableHash.Fnv1a("5:hanoi-4-r00")), instance.Seed);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    public void SortItemsArePermutation(int n)
    {
        for (var r = 0; r < 5; r++)
        {
            var instance = InstanceGenerator.Create(1, "sort", n, r);
            Assert.Equal(Enumerable.Range(1, n), instance.Items!.Order());
            Assert.Equal(ReferenceAlgorithms.SortCalls(instance.Items!), instance.ReferenceCalls);
            Assert.Equal(ReferenceAlgorithms.LowerBoundCompares(n), instance.LowerBoundCompares);
            Assert.Equal(ReferenceAlgorithms.CallBudget("sort", n), instance.CallBudget);
            Assert.Null(instance.Values);
            Assert.Null(instance.Disks);
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(31)]
    [InlineData(127)]
    public void SearchValuesSortedDistinctWithTarget(int n)
    {
        for (var r = 0; r < 5; r++)
        {
            var instance = InstanceGenerator.Create(1, "search", n, r);
            var values = instance.Values!;
            Assert.Equal(n, values.Length);
            Assert.Equal(values.Order(), values);
            Assert.Equal(n, values.Distinct().Count());
            Assert.All(values, v => Assert.InRange(v, 1, 10 * n));
            Assert.Contains(instance.Target!.Value, values);
            Assert.Null(instance.LowerBoundCompares);
            Assert.Equal(ReferenceAlgorithms.SearchCalls(values, instance.Target.Value), instance.ReferenceCalls);
        }
    }

    [Theory]
    [InlineData(3, 8)]
    [InlineData(5, 32)]
    public void HanoiInstance(int d, int calls)
    {
        var instance = InstanceGenerator.Create(1, "hanoi", d, 0);
        Assert.Equal(d, instance.Disks);
        Assert.Equal(calls, instance.ReferenceCalls);
        Assert.Equal(2 * calls, instance.CallBudget);
        Assert.Null(instance.Items);
        Assert.Null(instance.LowerBoundCompares);
    }

    [Fact]
    public void UnknownFamilyThrows() =>
        Assert.Throws<ArgumentException>(() => InstanceGenerator.Create(1, "other", 5, 0));

    [Fact]
    public void FamiliesList() => Assert.Equal(["sort", "search", "hanoi"], TaskFamilies.All);
}
