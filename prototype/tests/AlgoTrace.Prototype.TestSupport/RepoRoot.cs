namespace AlgoTrace.Prototype.TestSupport;

// the repository root: the first folder above the test binaries that holds schemas/common.v2.schema.json
public static class RepoRoot
{
    public static string Path { get; } = Find();

    public static string Schemas => System.IO.Path.Combine(Path, "schemas");

    public static string Examples => System.IO.Path.Combine(Schemas, "examples");

    public static string InvalidExamples => System.IO.Path.Combine(Examples, "invalid");

    public static string Prototype => System.IO.Path.Combine(Path, "prototype");

    public static string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "schemas", "common.v2.schema.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"no repository root above {AppContext.BaseDirectory}");
    }
}
