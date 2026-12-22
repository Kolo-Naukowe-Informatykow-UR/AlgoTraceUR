using System.Text.RegularExpressions;

namespace AlgoTrace.Prototype.TestSupport;

// the fenced blocks of docs/protocol/prompts.md by section: "3" for "## 3. ...", "5/Sortowanie" for a "###" under it
public sealed partial class ProtocolTexts
{
    private readonly Dictionary<string, string> _sections = new(StringComparer.Ordinal);

    private ProtocolTexts(string markdown)
    {
        string? top = null;
        string? current = null;
        var body = new List<string>();
        foreach (var line in markdown.Split('\n'))
        {
            var heading = Heading().Match(line);
            if (heading.Success)
            {
                Close(current, body);
                if (heading.Groups[1].Value == "##")
                {
                    top = heading.Groups[2].Value.Split('.')[0];
                    current = top;
                }
                else
                {
                    current = top + "/" + heading.Groups[2].Value.Trim();
                }

                continue;
            }

            body.Add(line);
        }

        Close(current, body);
    }

    public static ProtocolTexts Default { get; } =
        new(File.ReadAllText(RepoRoot.Combine("docs", "protocol", "prompts.md")).ReplaceLineEndings("\n"));

    // the text of a section without its heading and without its subsections
    public string Section(string key) =>
        _sections.TryGetValue(key, out var text) ? text : throw new KeyNotFoundException($"no section {key}");

    // the index-th fenced block of the kind (text, json) in the section, without the fences
    public string Block(string key, int index = 0, string kind = "text")
    {
        var blocks = Fenced().Matches(Section(key)).Where(m => m.Groups[1].Value == kind).ToArray();
        return index < blocks.Length
            ? blocks[index].Groups[2].Value
            : throw new KeyNotFoundException($"section {key} has no {kind} block {index}");
    }

    // inline code right after a lead-in in the prose; a line break inside it reads as a space
    public string InlineAfter(string key, string leadIn)
    {
        var section = Section(key);
        var start = section.IndexOf(leadIn + "`", StringComparison.Ordinal);
        if (start < 0)
        {
            throw new KeyNotFoundException($"section {key} has no inline code after {leadIn}");
        }

        start += leadIn.Length + 1;
        var end = section.IndexOf('`', start);
        return section[start..end].Replace("\n", " ");
    }

    private void Close(string? key, List<string> body)
    {
        if (key is not null)
        {
            _sections[key] = string.Join("\n", body);
        }

        body.Clear();
    }

    [GeneratedRegex(@"^(#{2,3}) (.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"```(text|json)\n(.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex Fenced();
}
