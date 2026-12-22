using AlgoTrace.Prototype.Environment;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Environment.Tests;

public sealed class PromptTextTests
{
    private static string MainText(string name) =>
        PromptText.FromFile(File.ReadAllText(RepoRoot.Combine("prototype", "prompts", "p1", "main", name)));

    [Fact]
    public void Sorting_text_gets_n_and_the_last_index()
    {
        var text = PromptText.Fill(MainText("sort.txt"), TaskFamilies.Sort, 5);

        Assert.StartsWith("There is a hidden array a of 5 distinct numbers at positions 0 to 4.", text);
        Assert.Contains("a[0] < a[1] < ... < a[4].", text);
        Assert.DoesNotContain("{", text);
    }

    [Fact]
    public void Hanoi_text_gets_the_number_of_disks()
    {
        var text = PromptText.Fill(MainText("hanoi.txt"), TaskFamilies.Hanoi, 3);

        Assert.Contains("and 3 disks of different sizes, numbered from 1 (the smallest) to 3 (the largest).", text);
        Assert.DoesNotContain("{", text);
    }

    [Fact]
    public void Search_text_gets_the_target()
    {
        var text = PromptText.Fill(MainText("search.txt"), TaskFamilies.Search, 15, 31);

        Assert.Contains("Goal: find the position of the number 31 in the array, or determine that 31 is not", text);
        Assert.Contains("index is from 0 to 14.", text);
        Assert.DoesNotContain("{", text);
    }

    [Fact]
    public void A_variable_of_another_task_is_refused()
    {
        Assert.Throws<ArgumentException>(() => PromptText.Fill(MainText("hanoi.txt"), TaskFamilies.Sort, 3));
        Assert.Throws<ArgumentException>(() => PromptText.Fill(MainText("search.txt"), TaskFamilies.Search, 3));
    }

    [Fact]
    public void System_prompt_and_reminder_have_no_variables()
    {
        Assert.Equal(MainText("system.txt"), PromptText.Fill(MainText("system.txt"), TaskFamilies.Hanoi, 3));
        Assert.Equal(MainText("reminder.txt"), PromptText.Fill(MainText("reminder.txt"), TaskFamilies.Sort, 3));
    }

    [Fact]
    public void A_file_loses_only_its_last_line_feed()
    {
        Assert.Equal("a\n\nb", PromptText.FromFile("a\n\nb\n"));
        Assert.Equal("a\n", PromptText.FromFile("a\n\n"));
        Assert.Throws<FormatException>(() => PromptText.FromFile("a\r\nb\n"));
        Assert.Throws<FormatException>(() => PromptText.FromFile("\uFEFFa\n"));
    }

    [Fact]
    public void Prompt_hash_covers_the_system_prompt_and_the_filled_task()
    {
        var system = MainText("system.txt");
        var n3 = PromptText.Sha256(system, PromptText.Fill(MainText("sort.txt"), TaskFamilies.Sort, 3));
        var n5 = PromptText.Sha256(system, PromptText.Fill(MainText("sort.txt"), TaskFamilies.Sort, 5));

        // computed with check_examples.sha256_hex(system + "\n\n" + task)
        Assert.Equal("f5a1be9fed9007535f43e647dc14b114269abd5dedc01b00cfa00088ea6cd9f8", n3);
        Assert.Equal("5035d5143e60511a57a1ab7cbc4e65d116a9b2467338f059346ef1e675f2979d", n5);
    }
}
