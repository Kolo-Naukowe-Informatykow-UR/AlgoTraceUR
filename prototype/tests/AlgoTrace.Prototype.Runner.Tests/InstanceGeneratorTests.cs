using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

public sealed class InstanceGeneratorTests
{
    static readonly GeneratorSettings Settings = new("pilot", 20261117, 70261117, 6, new Dictionary<string, IReadOnlyList<int>>
    {
        ["search"] = [2, 15, 63], ["sort"] = [2, 20, 5], ["hanoi"] = [1, 3, 5],
    });

    [Fact]
    public void The_same_settings_give_the_same_valid_rows_in_the_order_of_the_contract()
    {
        var rows = InstanceGenerator.Generate(Settings);
        var schemas = new SchemaValidator(RepoRoot.Schemas);

        Assert.Equal(rows.Select(r => r.ToJsonString()), InstanceGenerator.Generate(Settings).Select(r => r.ToJsonString()));
        Assert.All(rows, r => Assert.Empty(schemas.Errors(r, "instance")));
        Assert.Equal(Enumerable.Range(0, 54), rows.Select(r => (int)r["idx"]!));
        Assert.Equal(["sort 2", "sort 5", "sort 20", "hanoi 1", "hanoi 3", "hanoi 5", "search 2", "search 15", "search 63"],
            rows.Select(r => $"{r["task"]} {r["n"]}").Distinct());
        Assert.All(rows, r => Assert.Empty(r["checks"]!["failed"]!.AsArray()));
        Assert.All(rows, r => Assert.Equal(20261117 + (int)r["idx"]!, (long)r["seed"]!));
    }

    [Fact]
    public void Sort_gives_an_unsorted_permutation()
    {
        foreach (var row in Rows("sort"))
        {
            var array = Numbers(row["initial_state"]!["array"]!);
            Assert.Equal(Enumerable.Range(1, array.Length), array.Order());
            Assert.NotEqual(array.Order(), array);
        }
    }

    [Fact]
    public void Search_alternates_a_present_and_a_missing_target_inside_the_range()
    {
        foreach (var row in Rows("search"))
        {
            var array = Numbers(row["initial_state"]!["array"]!);
            var target = (int)row["initial_state"]!["target"]!;
            Assert.Equal(array.Distinct().Order(), array);
            Assert.InRange(target, array[0], array[^1]);
            Assert.Equal((int)row["rep"]! % 2 == 0, (bool)row["target_present"]!);
            Assert.Equal(Array.IndexOf(array, target), (int)row["answer"]!);
        }
    }

    [Fact]
    public void Faults_fall_into_the_range_of_the_protocol()
    {
        Assert.All(Rows("sort"), r => Assert.InRange(Position(r), (int)r["n"]!, 3 * (int)r["n"]!));
        Assert.All(Rows("hanoi").Where(r => (int)r["n"]! > 1),
            r => Assert.InRange(Position(r), 1 << ((int)r["n"]! - 2), 1 << ((int)r["n"]! - 1)));
        Assert.All(Rows("search"), r => Assert.Null(r["fault_schedule"]));
        Assert.All(InstanceGenerator.Generate(Settings with { BaseFaultSeed = null }), r => Assert.Null(r["fault_schedule"]));

        static int Position(JsonObject row) => (int)row["fault_schedule"]!["fault_position"]!;
    }

    // pins the hash, the random numbers and the draw: the files of the repository come out again on every computer
    [Fact]
    public void The_instance_files_of_the_repository_come_out_again()
    {
        AssertFile("offline.jsonl", new("pilot", 1, null, 3, new Dictionary<string, IReadOnlyList<int>> { ["sort"] = [5, 10] }));
        AssertFile("smoke.jsonl", new("pilot", 101, null, 1, new Dictionary<string, IReadOnlyList<int>>
        {
            ["sort"] = [5], ["hanoi"] = [3], ["search"] = [7],
        }));

        static void AssertFile(string name, GeneratorSettings settings)
        {
            var file = File.ReadAllLines(Path.Combine(RepoRoot.Path, "prototype", "configs", "instances", name)).Select(l => JsonNode.Parse(l)).ToList();
            var rows = InstanceGenerator.Generate(settings);
            Assert.Equal(file.Count, rows.Count);
            Assert.All(rows.Zip(file), p => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(p.First.ToJsonString()), p.Second), p.First.ToJsonString()));
        }
    }

    [Fact]
    public void A_size_without_a_problem_to_solve_is_refused() =>
        Assert.Throws<RunnerException>(() => InstanceGenerator.Generate(Settings with
        {
            Sizes = new Dictionary<string, IReadOnlyList<int>> { [TaskFamilies.Sort] = [1] },
        }));

    static IEnumerable<JsonObject> Rows(string task) =>
        InstanceGenerator.Generate(Settings).Where(r => (string?)r["task"] == task);

    static int[] Numbers(JsonNode array) => [.. array.AsArray().Select(v => v!.GetValue<int>())];
}
