using Microsoft.Extensions.AI;
using static AlgoTrace.Prototype.Adapters.Tests.AdapterFixtures;

namespace AlgoTrace.Prototype.Adapters.Tests;

// the scripted model sees only what a model sees: the tools, the task text and the results of its calls
public sealed class ScriptedChatClientTests
{
    const string Announce = "Before your first tool call, state in one sentence the approach you will use.";

    static readonly Dictionary<string, string> ParaNames = new()
    {
        ["compare"] = "check_pair",
        ["swap"] = "exchange",
        ["move"] = "move_disk",
        ["read"] = "get_value",
        ["done"] = "finish",
    };

    [Fact]
    public async Task First_turn_announces_the_approach_and_compares_the_first_pair()
    {
        using var model = Scripted();

        var response = await model.GetResponseAsync(History("There is a hidden array a of 5 distinct numbers at positions 0 to 4.\n\n" + Announce),
            new ChatOptions { Tools = Tools("sort-v1") }, TestContext.Current.CancellationToken);

        Assert.StartsWith("I will use bubble sort", response.Text, StringComparison.Ordinal);
        var call = Assert.Single(response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>());
        Assert.Equal("compare", call.Name);
        Assert.Equal("""{"i":0,"j":1}""", call.Raw());
        Assert.Equal("call_1_0", call.CallId);
        Assert.Equal("tool_call", response.FinishReason?.Value);
        Assert.Equal(ScriptedChatClient.Name, response.ModelId);
        Assert.True(response.Usage?.InputTokenCount > 50);
        Assert.Equal(1, response.Extra(AdapterKeys.Attempts));
        Assert.Null(response.Extra(AdapterKeys.RawRef));
    }

    [Fact]
    public async Task Greater_leads_to_a_swap_and_an_error_to_the_same_call_again()
    {
        using var model = Scripted();
        var options = new ChatOptions { Tools = Tools("sort-v1") };
        var history = History("There is a hidden array a of 3 distinct numbers at positions 0 to 2.");

        Assert.Equal(("compare", """{"i":0,"j":1}"""), await Turn(model, history, options, null));
        Assert.Equal(("swap", """{"i":0,"j":1}"""), await Turn(model, history, options, "greater"));
        Assert.Equal(("swap", """{"i":0,"j":1}"""), await Turn(model, history, options, "Error: the call was not executed.", isError: true));
        Assert.Equal(("compare", """{"i":1,"j":2}"""), await Turn(model, history, options, "ok"));
    }

    [Fact]
    public async Task Paraphrased_names_are_used_in_the_calls()
    {
        using var model = Scripted();
        var options = new ChatOptions { Tools = Tools("sort-v1", ParaNames) };
        var history = History("A list a with 2 different values is hidden from you; its indices are 0 to 1.");

        Assert.Equal(("check_pair", """{"i":0,"j":1}"""), await Turn(model, history, options, null));
        Assert.Equal(("finish", "{}"), await Turn(model, history, options, "less"));
    }

    [Fact]
    public async Task Hanoi_with_two_disks_takes_three_moves_and_done()
    {
        using var model = Scripted();
        var options = new ChatOptions { Tools = Tools("hanoi-v1") };
        var history = History("There are three pegs, numbered 0, 1 and 2, and 2 disks of different sizes.");

        var calls = new List<(string, string)>();
        for (var i = 0; i < 4; i++)
        {
            calls.Add(await Turn(model, history, options, "ok"));
        }

        Assert.Equal(
        [
            ("move", """{"from_peg":0,"to_peg":1}"""),
            ("move", """{"from_peg":0,"to_peg":2}"""),
            ("move", """{"from_peg":1,"to_peg":2}"""),
            ("done", "{}"),
        ], calls);
    }

    [Theory]
    [InlineData(30, 2)]
    [InlineData(40, 3)]
    [InlineData(35, -1)]
    public async Task Search_halves_the_range_and_answers_the_position(long target, int answer)
    {
        using var model = Scripted();
        var options = new ChatOptions { Tools = Tools("search-v1", ParaNames) };
        long[] array = [10, 20, 30, 40, 50, 60, 70];
        var history = History($"There is a hidden array a of 7 distinct integers at positions 0 to 6.\n\nGoal: find the position of the number {target} in the array.");

        (string Name, string Raw) call = ("", "");
        for (var turn = 0; turn < 10; turn++)
        {
            var index = call.Name == "get_value" ? int.Parse(call.Raw.Split(':')[1].TrimEnd('}'), System.Globalization.CultureInfo.InvariantCulture) : 0;
            call = await Turn(model, history, options, turn == 0 ? null : array[index].ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (call.Name == "finish")
            {
                break;
            }
        }

        Assert.Equal(("finish", $$"""{"index":{{answer}}}"""), call);
    }

    static ScriptedChatClient Scripted() => new(Ollama("http://localhost:9"), Retry(), Run());

    static List<ChatMessage> History(string text) => [new(ChatRole.System, "You act in an environment."), new(ChatRole.User, text)];

    // answers the last call of the history with this result (none on the first turn), then asks for the next call
    static async Task<(string Name, string Raw)> Turn(
        ScriptedChatClient model, List<ChatMessage> history, ChatOptions options, string? result, bool isError = false)
    {
        var last = history.SelectMany(m => m.Contents).OfType<FunctionCallContent>().LastOrDefault();
        if (last is not null && result is not null)
        {
            history.Add(new ChatMessage(ChatRole.Tool,
            [
                new FunctionResultContent(last.CallId, result)
                {
                    AdditionalProperties = isError ? new() { [AdapterKeys.IsError] = true } : null,
                },
            ]));
        }

        var response = await model.GetResponseAsync(history, options, TestContext.Current.CancellationToken);
        history.AddRange(response.Messages);
        var call = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
        return (call.Name, call.Raw());
    }
}
