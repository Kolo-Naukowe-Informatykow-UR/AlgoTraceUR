using System.Text.Json.Nodes;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace AlgoTrace.Prototype.Adapters.Tests;

// one wiremock server per test: answers in order, the last one repeats; the requests as they came
internal sealed class MockServer : IDisposable
{
    readonly WireMockServer _server = WireMockServer.Start();

    public string Url => _server.Url!;

    public int Requests => _server.LogEntries.Count();

    public IReadOnlyList<string> Bodies => [.. _server.LogEntries.Select(e => e.RequestMessage!.Body ?? "")];

    public JsonObject Body(int index) => JsonNode.Parse(Bodies[index])!.AsObject();

    public IReadOnlyList<string> Paths => [.. _server.LogEntries.Select(e => e.RequestMessage!.Path)];

    public string? Header(int index, string name) =>
        _server.LogEntries.ElementAt(index).RequestMessage!.Headers is { } headers &&
        headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } header
            ? string.Join(",", header.Value)
            : null;

    public static IResponseBuilder Json(int status, string body, TimeSpan? delay = null, params (string Name, string Value)[] headers)
    {
        var response = Response.Create().WithStatusCode(status).WithHeader("Content-Type", "application/json").WithBody(body);
        foreach (var (name, value) in headers)
        {
            response = response.WithHeader(name, value);
        }

        return delay is { } wait ? response.WithDelay(wait) : response;
    }

    // every request of any path gets the answers in this order; the last one stays
    public MockServer Sequence(params IResponseBuilder[] answers)
    {
        for (var i = 0; i < answers.Length; i++)
        {
            var mapping = _server.Given(Request.Create().UsingAnyMethod()).InScenario("answers");
            if (i > 0)
            {
                mapping = mapping.WhenStateIs($"answer-{i}");
            }

            if (i < answers.Length - 1)
            {
                mapping = mapping.WillSetStateTo($"answer-{i + 1}");
            }

            mapping.RespondWith(answers[i]);
        }

        return this;
    }

    public MockServer Route(string path, IResponseBuilder answer)
    {
        _server.Given(Request.Create().WithPath(path).UsingAnyMethod()).RespondWith(answer);
        return this;
    }

    public void Dispose() => _server.Stop();
}
