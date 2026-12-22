using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Runner;

// text files of the data contract: utf-8 without bom, lf, json without repeated keys
public static class ContractFile
{
    static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static readonly JsonDocumentOptions NoRepeatedKeys = new() { AllowDuplicateProperties = false };

    // null and an error when the file breaks a rule
    public static string? ReadText(string path, string label, ICollection<string> errors)
    {
        if (!File.Exists(path))
        {
            errors.Add($"{label}: file not found");
            return null;
        }

        string text;
        try
        {
            text = Strict.GetString(File.ReadAllBytes(path));
        }
        catch (DecoderFallbackException)
        {
            errors.Add($"{label}: not utf-8");
            return null;
        }

        if (text.StartsWith('\uFEFF'))
        {
            errors.Add($"{label}: starts with a byte order mark");
            return null;
        }

        if (text.Contains('\r'))
        {
            errors.Add($"{label}: line ends must be lf");
            return null;
        }

        return text;
    }

    public static JsonObject? ParseObject(string text, string label, ICollection<string> errors)
    {
        try
        {
            if (JsonNode.Parse(text, documentOptions: NoRepeatedKeys) is JsonObject json)
            {
                return json;
            }

            errors.Add($"{label}: not a json object");
        }
        catch (JsonException e)
        {
            errors.Add($"{label}: {e.Message}");
        }

        return null;
    }
}
