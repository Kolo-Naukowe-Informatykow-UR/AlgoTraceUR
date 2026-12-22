using System.Text.Json.Nodes;
using AlgoTrace.Prototype.Environment;

namespace AlgoTrace.Prototype.Runner;

// identifiers over canonical json (rfc 8785), the same rule as in schemas/check_examples.py
public static class RunIds
{
    public static string ConfigSha256(JsonObject config) => CanonicalJson.Sha256(config);

    public static string RunId(
        string seriesId, string configSha256, string modelKey, string instanceId, int repetition, int runAttempt) =>
        CanonicalJson.Sha256(new JsonObject
        {
            ["series_id"] = seriesId,
            ["config_sha256"] = configSha256,
            ["model_key"] = modelKey,
            ["instance_id"] = instanceId,
            ["repetition"] = repetition,
            ["run_attempt"] = runAttempt,
        })[..16];
}
