using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.Adapters;

// one attempt as the raw file keeps it
public sealed record RawAttempt(int? Status, IReadOnlyDictionary<string, string> Headers, string? Body, long DurationMs, long WaitMs);

// <run_id>.raw.jsonl: one line per request with all its attempts (adapters.md section 3); headers with keys,
// the key parameter of the address and any copy of the key value never reach the file
public sealed partial class RawLog(string path, string? secret)
{
    static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public string Path { get; } = path;

    public void Append(int n, DateTimeOffset ts, HttpRequestRecord request, IReadOnlyList<RawAttempt> attempts)
    {
        var line = new JsonObject
        {
            ["n"] = n,
            ["ts"] = ts.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["method"] = request.Method,
            ["url"] = MaskUrl(request.Url),
            ["request"] = Body(request.Body),
            ["attempts"] = new JsonArray([.. attempts.Select(Attempt)]),
        };
        var text = line.ToJsonString(Options);
        if (!string.IsNullOrEmpty(secret))
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }

        // written and flushed to disk before the adapter returns
        using var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(new UTF8Encoding(false).GetBytes(text + "\n"));
        stream.Flush(true);
    }

    public static string? MaskUrl(Uri? url) => url is null ? null : KeyParameter().Replace(url.ToString(), "$1").TrimEnd('?', '&');

    static JsonObject Attempt(RawAttempt attempt)
    {
        var headers = new JsonObject();
        foreach (var (name, value) in attempt.Headers.Where(h => !RecordingHandler.IsSecretHeader(h.Key)).OrderBy(h => h.Key, StringComparer.Ordinal))
        {
            headers[name] = value;
        }

        return new JsonObject
        {
            ["status"] = attempt.Status,
            ["headers"] = headers,
            ["body"] = Body(attempt.Body),
            ["duration_ms"] = attempt.DurationMs,
            ["wait_ms"] = attempt.WaitMs,
        };
    }

    // a json body stays json, anything else stays text
    static JsonNode? Body(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return body;
        }
    }

    [GeneratedRegex("([?&])key=[^&]*&?", RegexOptions.IgnoreCase)]
    private static partial Regex KeyParameter();
}
