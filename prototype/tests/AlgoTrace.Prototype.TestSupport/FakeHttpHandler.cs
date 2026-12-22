using System.Net;
using System.Text;

namespace AlgoTrace.Prototype.TestSupport;

// an http server in memory for adapters: answers in order (the last one repeats) and keeps every request
public sealed class FakeHttpHandler(params (int Status, string Body)[] answers) : HttpMessageHandler
{
    public List<(string Method, string Url, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method.Method, request.RequestUri!.ToString(), body));
        var (status, text) = answers[Math.Min(Requests.Count, answers.Length) - 1];
        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(text, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }
}
