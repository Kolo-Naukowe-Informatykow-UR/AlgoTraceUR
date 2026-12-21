using Microsoft.Extensions.AI;
using ToolCallingSandbox.Agent;
using ToolCallingSandbox.Models;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Experiments;

public static class ExitCodes
{
    public const int Done = 0;
    public const int Unexpected = 1;
    public const int BadOptions = 2;
    public const int DailyQuota = 3;
    public const int Cancelled = 130;
}

// generate writes the setup of an experiment folder; run executes the missing runs of it
public static class ExperimentRunner
{
    public static int Generate(string planPath, string outFolder, TextWriter output)
    {
        if (!File.Exists(planPath))
        {
            output.WriteLine($"plan file not found: {planPath}");
            return ExitCodes.BadOptions;
        }

        var plan = ExperimentPlan.Load(planPath);
        var store = new RunStore(outFolder);
        if (store.HasRuns)
        {
            output.WriteLine($"{store.Folder} already has runs; use another folder or delete it first");
            return ExitCodes.BadOptions;
        }

        var instances = plan.CreateInstances();
        store.WriteSetup(File.ReadAllText(planPath), instances);
        output.WriteLine($"plan '{plan.Name}': {instances.Count} instances, {plan.Expand().Count()} runs, written to {store.Folder}");
        return ExitCodes.Done;
    }

    public static async Task<int> RunAsync(
        string folder,
        string? modelKey,
        int? maxRuns,
        TextWriter output,
        CancellationToken cancellationToken,
        Func<ModelSpec, TaskInstance, IChatClient>? clientFactory = null)
    {
        var store = new RunStore(folder);
        if (!File.Exists(store.PlanPath) || !File.Exists(store.InstancesPath))
        {
            output.WriteLine($"{store.Folder} has no plan.json or instances.json; run generate first");
            return ExitCodes.BadOptions;
        }

        var plan = store.LoadPlan();
        if (modelKey is not null && plan.Models.All(model => model.Key != modelKey))
        {
            output.WriteLine($"model '{modelKey}' is not in the plan; models: {string.Join(", ", plan.Models.Select(model => model.Key))}");
            return ExitCodes.BadOptions;
        }

        var runs = plan.Expand(modelKey).ToList();
        if (clientFactory is null)
        {
            var missing = runs.Select(run => run.Model).Distinct().Select(ModelGateway.MissingKey).OfType<string>().Distinct().ToList();
            if (missing.Count > 0)
            {
                output.WriteLine($"environment variable {string.Join(", ", missing)} is not set; put the api key there, never in a file");
                return ExitCodes.BadOptions;
            }
        }

        var instances = store.LoadInstances();
        store.RemoveTemporaryFiles();
        var pacer = new Pacer();
        var done = runs.Count(run => store.Exists(run.Spec.RunId));
        var started = 0;
        output.WriteLine($"plan '{plan.Name}': {runs.Count} runs, {done} already done");

        foreach (var run in runs)
        {
            if (store.Exists(run.Spec.RunId))
            {
                continue;
            }

            if (maxRuns is { } limit && started >= limit)
            {
                output.WriteLine($"stopped after {started} runs (--max-runs)");
                break;
            }

            started++;
            var instance = instances[run.Spec.InstanceId];
            try
            {
                var record = await AgentRunner.RunAsync(run.Spec, instance, run.Model, plan.RunLimits, pacer, cancellationToken, clientFactory);
                for (var repeat = 0; record.EndReason == EndReasons.ProviderError && repeat < plan.RunLimits.ProviderRepeats; repeat++)
                {
                    // one more try from zero: a fresh environment and agent
                    output.WriteLine($"{run.Spec.RunId}: provider error, repeating the run: {record.Error}");
                    record = await AgentRunner.RunAsync(run.Spec, instance, run.Model, plan.RunLimits, pacer, cancellationToken, clientFactory);
                }

                store.Save(record);
                done++;
                output.WriteLine($"[{done}/{runs.Count}] {record.Summary()}");
            }
            catch (QuotaExhaustedException exception)
            {
                store.AppendStop(run.Model.Key, run.Spec.RunId, exception.QuotaId, exception.Message);
                output.WriteLine($"daily quota {exception.QuotaId} of model '{run.Model.Key}' is used up at {run.Spec.RunId}; " +
                    "nothing was saved for this run; resume after the daily quota resets, midnight Pacific time");
                return ExitCodes.DailyQuota;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                output.WriteLine($"cancelled; {run.Spec.RunId} was not saved");
                return ExitCodes.Cancelled;
            }
        }

        return ExitCodes.Done;
    }
}
