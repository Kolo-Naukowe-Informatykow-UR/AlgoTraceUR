using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Environment;

// run log: utf-8 without bom, one event per line, lf, flushed after every line
public sealed class JsonlEventSink : IRunEventSink, IDisposable
{
    // fields in the order they were added (the order of the schema properties), < and > as they are
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private readonly TextWriter _writer;
    private readonly bool _owns;

    public JsonlEventSink(TextWriter writer)
    {
        _writer = writer;
    }

    public JsonlEventSink(string path)
    {
        _writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        _owns = true;
    }

    public static string Line(JsonObject runEvent) => runEvent.ToJsonString(Options);

    public void Write(JsonObject runEvent)
    {
        _writer.Write(Line(runEvent));
        _writer.Write('\n');
        _writer.Flush();
    }

    public void Dispose()
    {
        if (_owns)
        {
            _writer.Dispose();
        }
    }
}
