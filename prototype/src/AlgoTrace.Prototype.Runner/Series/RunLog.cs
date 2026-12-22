using System.Text.Json;
using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// a run log read back; without run_end the run was interrupted, a cut last line is skipped
public sealed record RunLog(JsonObject Start, JsonObject? End, IReadOnlyList<JsonObject> Events)
{
    public bool Closed => End is not null && EndReason != EndReasons.Interrupted;

    public string? EndReason => (string?)End?["end_reason"];

    public string? SupersededBy => (string?)End?["superseded_by"];

    public string? ErrorType => (string?)End?["error"]?["type"];

    public string? ModelReturned => (string?)Turns.LastOrDefault()?["model_returned"];

    // run_end.cost, without run_end the sum of the turns
    public decimal Cost => End is not null ? Amount(End) : Turns.Sum(Amount);

    IEnumerable<JsonObject> Turns => Events.Where(e => (string?)e["event"] == "model_turn");

    // null when not even run_start was written
    public static RunLog? Read(string path)
    {
        var events = new List<JsonObject>();
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
        {
            try
            {
                events.Add(JsonNode.Parse(lines[i])!.AsObject());
            }
            catch (JsonException) when (i == lines.Length - 1)
            {
                break;
            }
            catch (JsonException e)
            {
                throw new RunnerException($"{Path.GetFileName(path)} line {i + 1}: {e.Message}");
            }
        }

        if (events.Count == 0 || (string?)events[0]["event"] != "run_start")
        {
            return null;
        }

        return new RunLog(events[0], (string?)events[^1]["event"] == "run_end" ? events[^1] : null, events);
    }

    // no price: cost null counts as 0
    static decimal Amount(JsonObject runEvent) =>
        runEvent["cost"]?["amount"] is { } amount ? ExperimentConfig.Decimal(amount) : 0;
}

// a problem of the configuration or of this computer: its message and exit code 1
public sealed class RunnerException(string message) : Exception(message);
