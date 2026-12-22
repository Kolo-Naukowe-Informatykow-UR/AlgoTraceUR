using System.Diagnostics;

namespace AlgoTrace.Prototype.Adapters;

// what went out in the first attempt of a request
public sealed record HttpRequestRecord(string Method, Uri? Url, string? Body);

// one http attempt: the status and headers the sdk hides, the body as text; status null when no answer came
public sealed record HttpAttemptRecord(int? Status, IReadOnlyDictionary<string, string> Headers, string? Body, long DurationMs);

// sits under the sdk or the http client of an adapter and records every attempt for the retry loop and the raw file
public sealed class RecordingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    static readonly HashSet<string> SecretHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "authorization", "x-api-key", "x-goog-api-key", "api-key", "cookie", "set-cookie", "proxy-authorization",
    };

    public HttpRequestRecord? Request { get; private set; }

    public HttpAttemptRecord? Last { get; private set; }

    // headers the adapter fixes over what the sdk set (the api version of the model entry)
    public IReadOnlyDictionary<string, string> FixedHeaders { get; set; } = new Dictionary<string, string>();

    public void BeginRequest()
    {
        Request = null;
        Last = null;
    }

    public void BeginAttempt() => Last = null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        foreach (var (name, value) in FixedHeaders)
        {
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (Request is null)
        {
            // buffered content can be read again by the inner handler
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Request = new HttpRequestRecord(request.Method.Method, request.RequestUri, body);
        }

        var started = Stopwatch.GetTimestamp();
        var response = await base.SendAsync(request, cancellationToken);
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        Last = new HttpAttemptRecord((int)response.StatusCode, Headers(response), text, Elapsed(started));
        return response;
    }

    public static bool IsSecretHeader(string name) => SecretHeaders.Contains(name);

    static Dictionary<string, string> Headers(HttpResponseMessage response) =>
        response.Headers.Concat(response.Content.Headers)
            .Where(h => !IsSecretHeader(h.Key))
            .ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);

    static long Elapsed(long started) => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
