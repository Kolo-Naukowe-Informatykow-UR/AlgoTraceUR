using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Adapters;
using AlgoTrace.Prototype.TestSupport;

namespace AlgoTrace.Prototype.Runner.Tests;

// model entries for runner tests: the pilot example where it has one, a gemini entry like it
internal static class Models
{
    public const string KeyVariable = "TEST_KEY";

    // the ollama entry of the pilot example with temperature and top_p null, as series configs have them
    public static ModelEntry Ollama()
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Examples, "experiment-config.pilot-sort.json")))!;
        var entry = config["models"]!.AsArray().Single(m => m!["provider"]!.GetValue<string>() == "ollama")!.DeepClone().AsObject();
        entry["settings"]!["temperature"] = null;
        entry["settings"]!["top_p"] = null;
        return ModelEntry.FromJson(entry);
    }

    public static ModelEntry Gemini() => ModelEntry.FromJson(JsonNode.Parse($$"""
        {
          "model_key": "gemini-4-hydrogen", "provider": "gcp.gen_ai", "model": "gemini-4-hydrogen",
          "model_version": "gemini-4-hydrogen",
          "api": { "base_url": "http://gemini.test", "api_version": "v1beta", "api_key_env": "{{KeyVariable}}" },
          "settings": {
            "temperature": null, "top_p": null, "seed": null, "max_output_tokens": 8192,
            "reasoning": { "mode": "adaptive", "effort": "low", "budget_tokens": null },
            "tool_choice": "auto", "parallel_tool_calls": true, "strict_tools": false, "provider_options": {}
          },
          "timeouts": { "request_timeout_s": 300, "run_timeout_s": 10800 },
          "local": null, "price": null
        }
        """)!.AsObject());
}
