using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Tests;

public class ReferenceAlgorithmTests
{
    [Theory]
    [InlineData("sort", 5, 42)]
    [InlineData("sort", 10, 182)]
    [InlineData("sort", 15, 422)]
    [InlineData("search", 7, 16)]
    [InlineData("search", 31, 64)]
    [InlineData("search", 127, 256)]
    [InlineData("hanoi", 3, 16)]
    [InlineData("hanoi", 4, 32)]
    [InlineData("hanoi", 5, 64)]
    public void BudgetsMatchTable(string family, int size, int expected) =>
        Assert.Equal(expected, ReferenceAlgorithms.CallBudget(family, size));

    [Fact]
    public void UnknownFamilyBudgetThrows() =>
        Assert.Throws<ArgumentException>(() => ReferenceAlgorithms.CallBudget("other", 3));

    [Theory]
    [InlineData(5, 7)]
    [InlineData(10, 22)]
    [InlineData(15, 41)]
    public void LowerBounds(int n, int expected) =>
        Assert.Equal(expected, ReferenceAlgorithms.LowerBoundCompares(n));

    [Theory]
    [InlineData(new[] { 1, 2, 3 }, 3)]
    [InlineData(new[] { 3, 2, 1 }, 7)]
    [InlineData(new[] { 2, 1 }, 3)]
    [InlineData(new[] { 1 }, 1)]
    public void SortCallsOnKnownInputs(int[] items, int expected) =>
        Assert.Equal(expected, ReferenceAlgorithms.SortCalls(items));

    [Fact]
    public void SortCallsDoesNotChangeInput()
    {
        int[] items = [3, 1, 2];
        ReferenceAlgorithms.SortCalls(items);
        Assert.Equal([3, 1, 2], items);
    }

    [Theory]
    [InlineData(5, 2)]
    [InlineData(9, 4)]
    [InlineData(1, 3)]
    [InlineData(7, 3)]
    public void SearchCallsOnKnownInputs(int target, int expected) =>
        Assert.Equal(expected, ReferenceAlgorithms.SearchCalls([1, 3, 5, 7, 9], target));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 8)]
    [InlineData(5, 32)]
    public void HanoiCalls(int disks, int expected) =>
        Assert.Equal(expected, ReferenceAlgorithms.HanoiCalls(disks));

    [Fact]
    public void Fnv1aKnownValues()
    {
        Assert.Equal(2166136261u, StableHash.Fnv1a(""));
        Assert.Equal(0xE40C292Cu, StableHash.Fnv1a("a"));
    }
}
