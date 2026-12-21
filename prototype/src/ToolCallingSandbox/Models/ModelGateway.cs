using Microsoft.Extensions.AI;
using ToolCallingSandbox.Tasks;

namespace ToolCallingSandbox.Models;

// creates the raw chat client of one run; metering and the tool loop go on top in the agent runner
public static class ModelGateway
{
    // name of the key variable a model needs but cannot read, null when all is set
    public static string? MissingKey(ModelSpec spec)
    {
        if (spec.Provider != Providers.Gemini)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(spec.ApiKeyVariable))
        {
            return "(apiKeyVariable of model " + spec.Key + ")";
        }

        return Secrets.Read(spec.ApiKeyVariable) is null ? spec.ApiKeyVariable : null;
    }

    public static IChatClient Create(ModelSpec spec, TaskInstance instance) => spec.Provider switch
    {
        Providers.Gemini => CreateGemini(spec),
        Providers.Scripted => new ScriptedChatClient(instance, spec.Scenarios ?? []),
        _ => throw new ArgumentException($"unknown provider '{spec.Provider}'", nameof(spec)),
    };

    private static IChatClient CreateGemini(ModelSpec spec)
    {
        var key = Secrets.Read(spec.ApiKeyVariable ?? "")
            ?? throw new InvalidOperationException($"environment variable {spec.ApiKeyVariable} is not set");

        // no retry options: the sdk sends one attempt per call and the metering client retries.
        // the sdk timeout is only a backstop behind the attempt timeout of the metering client
        var httpOptions = new Google.GenAI.Types.HttpOptions { Timeout = spec.AttemptTimeoutMs + 5000 };
        var client = new Google.GenAI.Client(apiKey: key, httpOptions: httpOptions);
        return client.AsIChatClient(spec.ModelId);
    }
}
