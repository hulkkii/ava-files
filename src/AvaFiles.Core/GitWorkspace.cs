using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AvaFiles.Core;

public sealed record GitChange(string Path, char Index, char WorkTree, string? OriginalPath = null)
{
    public string Code => $"{Index}{WorkTree}".Replace(' ', '·');
    public string Description => Index == '?' ? "Untracked" : $"Staged: {Describe(Index)} · Working tree: {Describe(WorkTree)}";

    static string Describe(char code) => code switch
    {
        ' ' => "unchanged", '?' => "untracked", 'M' => "modified", 'T' => "type changed", 'A' => "added",
        'D' => "deleted", 'R' => "renamed", 'C' => "copied", 'U' => "unmerged", _ => code.ToString()
    };
}

public sealed class GitCommandException(string message, int exitCode) : IOException(message)
{
    public int ExitCode { get; } = exitCode;
}

public sealed class GitWorkspace
{
    static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    readonly Dictionary<string, GitChange> files = new(Paths);
    readonly HashSet<string> directories = new(Paths);

    public string Root { get; }
    public string Branch { get; }
    public IReadOnlyCollection<GitChange> Changes => files.Values;
    public GitChange? ChangeAt(string path) => files.GetValueOrDefault(path);
    public bool HasChangedChildren(string path) => directories.Contains(path);

    GitWorkspace(string root, string branch, IEnumerable<GitChange> changes)
    {
        Root = root;
        Branch = branch;
        foreach (var change in changes)
        {
            if (files.TryGetValue(change.Path, out var existing) && (change.Index == '?' || existing.Index == '?'))
                files[change.Path] = (change.Index == '?' ? existing : change) with { WorkTree = '?' };
            else files[change.Path] = change;
            MarkParents(change.Path);
            if (change.OriginalPath != null) MarkParents(change.OriginalPath);
        }
        void MarkParents(string path)
        {
            for (var dir = Path.GetDirectoryName(path); dir != null && !Paths.Equals(root, dir) && directories.Add(dir); dir = Path.GetDirectoryName(dir)) { }
        }
    }

    public static async Task<GitWorkspace?> ReadAsync(string folder, CancellationToken token)
    {
        if (ArchiveLocation.IsArchiveLocation(folder) || RepositoryFiles.FindRoot(folder) is not { } root) return null;
        var filterOptions = await GitDiff.FilterOverridesAsync(root, token).ConfigureAwait(false);
        var output = await RunAsync(root, [..filterOptions, "status", "--porcelain=v2", "--branch", "--no-ahead-behind",
            "--untracked-files=all", "--ignore-submodules=dirty", "-z"], token).ConfigureAwait(false);
        var records = output.Split('\0');
        string branch = "", oid = "";
        List<GitChange> changes = [];
        for (int i = 0; i < records.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string record = records[i];
            if (record.Length == 0) continue;
            if (record.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = record[14..];
            else if (record.StartsWith("# branch.oid ", StringComparison.Ordinal)) oid = record[13..];
            else if (record.StartsWith("? ", StringComparison.Ordinal)) changes.Add(new(Absolute(record[2..]), '?', '?'));
            else if (record[0] is '1' or '2' or 'u')
            {
                int count = record[0] switch { '1' => 9, '2' => 10, _ => 11 };
                var fields = record.Split(' ', count);
                if (fields.Length != count || fields[1].Length != 2) throw new IOException("Invalid Git status record.");
                string? original = record[0] == '2' ? Absolute(records[++i]) : null;
                string status = fields[1].Replace('.', ' ');
                changes.Add(new(Absolute(fields[^1]), status[0], status[1], original));
            }
        }
        if (branch == "(detached)") branch = $"HEAD @ {oid[..Math.Min(8, oid.Length)]}";
        return new(root, branch, changes);
        string Absolute(string relative) => Path.GetFullPath(relative, root);
    }

    public static async Task<string[]> WorktreesAsync(string folder, CancellationToken token, bool excludeCurrent = false)
    {
        string output = await RunAsync(folder, ["worktree", "list", "--porcelain", "-z"], token).ConfigureAwait(false);
        var paths = output.Split("\0\0", StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\0')).Where(fields => fields[0].StartsWith("worktree ", StringComparison.Ordinal)
                && !fields.Contains("bare")).Select(fields => Path.GetFullPath(fields[0][9..])).Where(Directory.Exists).ToArray();
        if (!excludeCurrent || paths.Length == 0) return paths;

        string? current = RepositoryFiles.FindRoot(folder);
        if (!paths.Contains(current, Paths))
        {
            // Git lists the physical paths even when the current folder was opened through a link.
            string physical = await RunAsync(folder, ["rev-parse", "--show-toplevel"], token).ConfigureAwait(false);
            if (physical.EndsWith('\n')) physical = physical[..^1];
            if (OperatingSystem.IsWindows() && physical.EndsWith('\r')) physical = physical[..^1];
            current = Path.GetFullPath(physical);
        }
        return paths.Where(path => !Paths.Equals(path, current)).ToArray();
    }

    public static async Task<string> RunAsync(string folder, IEnumerable<string> args, CancellationToken token,
        int limit = 16 * 1024 * 1024, bool allowChanges = false)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var arg in new[] { "--no-optional-locks", "--no-pager", "--literal-pathspecs", "-c", "core.fsmonitor=false" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception ex) { throw new IOException("Git is unavailable.", ex); }
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        using var registration = token.Register(Stop);
        var stdout = Read(process.StandardOutput, limit);
        var stderr = Read(process.StandardError, 64 * 1024);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 && !(allowChanges && process.ExitCode == 1))
        {
            string details = stderr.Result.Trim();
            throw new GitCommandException(RepositoryFiles.OwnershipError(details, folder) ??
                (details.Length > 0 ? details : "Git command failed."), process.ExitCode);
        }
        return stdout.Result;

        async Task<string> Read(StreamReader reader, int max)
        {
            var output = new StringBuilder();
            char[] buffer = new char[4096];
            int length;
            while ((length = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + length > max) { Stop(); throw new IOException("Git output exceeds the display limit."); }
                output.Append(buffer, 0, length);
            }
            return output.ToString();
        }
    }
}
