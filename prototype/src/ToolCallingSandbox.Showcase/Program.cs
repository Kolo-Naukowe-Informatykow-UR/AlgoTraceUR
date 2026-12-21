using ToolCallingSandbox.Experiments;
using ToolCallingSandbox.Showcase;

// options: --experiments <folder with experiment folders> --settings <showcase.json> --urls <address>
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://localhost:5080");
}

var settings = ExperimentPlan.Load(builder.Configuration["settings"] ?? Path.Combine(AppContext.BaseDirectory, "showcase.json"));
var live = new LiveRuns(settings);
var library = new ExperimentLibrary(builder.Configuration["experiments"]);

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/setup", () => Results.Ok(new { Live = live.Setup(), Experiments = library.Names(), live.IsBusy }));

app.MapGet("/api/live", (string model, string family, int size, double fault, CancellationToken cancellationToken) =>
{
    var request = new LiveRequest(model, family, size, fault);
    if (live.Check(request) is { } problem)
    {
        return Results.BadRequest(new { Message = problem });
    }

    return live.IsBusy
        ? Results.Conflict(new { Message = "another live run is in progress" })
        : TypedResults.ServerSentEvents(live.StreamAsync(request, cancellationToken));
});

app.MapGet("/api/experiments/{name}/runs", (string name) =>
    library.Runs(name) is { } runs ? Results.Ok(runs) : Results.NotFound());

app.MapGet("/api/experiments/{name}/runs/{runId}", (string name, string runId) =>
    library.Run(name, runId) is { } run ? Results.Ok(run) : Results.NotFound());

app.MapGet("/api/experiments/{name}/summary", (string name) =>
    library.Summary(name) is { } summary ? Results.Ok(summary) : Results.NotFound());

app.Logger.LogInformation("experiments: {Root}", library.Root ?? "(none, pass --experiments <folder>)");
app.Run();
