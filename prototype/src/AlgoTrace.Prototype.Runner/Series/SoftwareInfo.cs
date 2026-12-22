using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace AlgoTrace.Prototype.Runner;

// run_start.software: where the series runs; null = unknown
public static class SoftwareInfo
{
    static readonly string[] LockFiles =
    [
        "prototype/global.json",
        "prototype/Directory.Packages.props",
        "prototype/src/AlgoTrace.Prototype.Runner/packages.lock.json",
    ];

    public static JsonObject Collect(string root)
    {
        var commit = Git(root, "rev-parse HEAD")?.Trim();
        var changes = commit is null ? null : Git(root, "status --porcelain");
        return new JsonObject
        {
            ["git_commit"] = commit,
            ["git_dirty"] = changes is null ? null : changes.Length > 0,
            ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["os"] = RuntimeInformation.OSDescription,
            ["lock_sha256"] = LockSha256(root),
            ["local_server"] = null,
        };
    }

    static string? LockSha256(string root)
    {
        var paths = LockFiles.Select(f => Path.Combine(root, f)).ToList();
        return paths.All(File.Exists)
            ? Convert.ToHexStringLower(SHA256.HashData([.. paths.SelectMany(File.ReadAllBytes)]))
            : null;
    }

    static string? Git(string root, string arguments)
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            git.ErrorDataReceived += (_, _) => { };
            git.BeginErrorReadLine();
            var text = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            return git.ExitCode == 0 ? text : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}
