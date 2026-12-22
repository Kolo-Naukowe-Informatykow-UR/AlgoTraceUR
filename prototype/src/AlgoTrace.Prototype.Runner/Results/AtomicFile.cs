using System.Text;

namespace AlgoTrace.Prototype.Runner;

public static class AtomicFile
{
    const int MoveAttempts = 5;

    // a temporary file in the same folder, fsync, rename: a reader sees the old or the new file, never a half
    public static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }

        Move(temporary, path, overwrite: true);
    }

    // on windows a scanner can hold a new file for a moment
    public static void Move(string from, string to, bool overwrite)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(from, to, overwrite);
                return;
            }
            catch (Exception e) when (attempt < MoveAttempts && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100 * attempt);
            }
        }
    }
}
