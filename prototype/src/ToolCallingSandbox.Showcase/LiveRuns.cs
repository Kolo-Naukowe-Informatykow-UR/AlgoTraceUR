using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Showcase;

public sealed record LiveRequest(string Model, string Family, int Size, double Fault);

// one live run at a time, streamed as server-sent events: start, request, retry, call, end or failure
public sealed class LiveRuns(ExperimentPlan settings)
{
    private static readonly JsonSerializerOptions Compact = new(Json.Options) { WriteIndented = false };

    private readonly SemaphoreSlim _gate = new(1, 1);

    // one pacer for every live run keeps the free tier spacing across runs
    private readonly Pacer _pacer = new();

    public bool IsBusy => _gate.CurrentCount == 0;

    public object Setup() => new
    {
        Models = settings.Models.Select(model => new
        {
            model.Key,
            model.ModelId,
            model.Provider,
            model.Scenarios,
            Available = ModelGateway.MissingKey(model) is null,
        }),
        Tasks = TaskFamilies.All.Select(family => new { Family = family, Sizes = Sizes(family) }),
        FaultRates = settings.Experiments.SelectMany(experiment => experiment.FaultRates).Distinct().Order(),
    };

    // an error text for a request the showcase does not offer, null when it is fine
    public string? Check(LiveRequest request)
    {
        if (settings.Models.FirstOrDefault(model => model.Key == request.Model) is not { } model)
        {
            return $"unknown model '{request.Model}'";
        }

        if (ModelGateway.MissingKey(model) is { } variable)
        {
            return $"environment variable {variable} is not set";
        }

        if (!Sizes(request.Family).Contains(request.Size))
        {
            return $"no task '{request.Family}' of size {request.Size}";
        }

        return settings.Experiments.Any(experiment => experiment.FaultRates.Contains(request.Fault))
            ? null
            : $"fault rate {request.Fault} is not offered";
    }

    public async IAsyncEnumerable<SseItem<string>> StreamAsync(
        LiveRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            yield return Event("failure", new { Message = "another live run is in progress" });
            yield break;
        }

        try
        {
            var model = settings.Models.Single(item => item.Key == request.Model);
            var repetition = Random.Shared.Next(1, 100);
            var instance = InstanceGenerator.Create(settings.Seed, request.Family, request.Size, repetition);
            var percent = (int)Math.Round(request.Fault * 100);
            var spec = new RunSpec(
                string.Create(CultureInfo.InvariantCulture, $"live-{model.Key}-{instance.InstanceId}-f{percent:00}"),
                "live", model.Key, model.ModelId, request.Family, request.Size, repetition, request.Fault, instance.InstanceId);

            yield return Event("start", new { Spec = spec, Instance = instance, Limits = settings.RunLimits });

            var channel = Channel.CreateUnbounded<SseItem<string>>(new UnboundedChannelOptions { SingleReader = true });
            var observer = new ChannelObserver(channel.Writer);
            var run = Task.Run(async () =>
            {
                try
                {
                    var record = await AgentRunner.RunAsync(spec, instance, model, settings.RunLimits, _pacer, cancellationToken,
                        observer: observer);
                    channel.Writer.TryWrite(Event("end", record with { RequestLog = [], CallLog = [] }));
                }
                catch (QuotaExhaustedException exception)
                {
                    channel.Writer.TryWrite(Event("failure", new { Message = $"daily quota {exception.QuotaId} is used up; try again after 9:00 Polish time" }));
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    channel.Writer.TryWrite(Event("failure", new { Message = Secrets.Redact(exception.Message) }));
                }
                finally
                {
                    channel.Writer.TryComplete();
                }
            }, CancellationToken.None);

            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }

            await run;
        }
        finally
        {
            _gate.Release();
        }
    }

    private IReadOnlyList<int> Sizes(string family) =>
        [.. settings.Experiments.SelectMany(experiment => experiment.Sizes.GetValueOrDefault(family) ?? []).Distinct().Order()];

    private static SseItem<string> Event(string type, object payload) =>
        new(Secrets.Redact(JsonSerializer.Serialize(payload, Compact)), type);

    private sealed class ChannelObserver(ChannelWriter<SseItem<string>> writer) : IRunObserver
    {
        public void OnRequest(ModelRequestRecord request) => writer.TryWrite(Event("request", request));

        public void OnRetry(AttemptRecord attempt, TimeSpan wait) =>
            writer.TryWrite(Event("retry", new { Attempt = attempt, WaitMs = Math.Round(wait.TotalMilliseconds) }));

        public void OnCall(ToolCallRecord call) => writer.TryWrite(Event("call", call));
    }
}
