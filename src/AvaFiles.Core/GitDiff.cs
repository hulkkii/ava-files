namespace AvaFiles.Core;

public enum GitDiffKind { Staged, Unstaged }

public static class GitDiff
{
    const int PreviewLimit = 256 * 1024;

    public static bool HasStaged(GitChange change) => change.Index is not (' ' or '?');
    public static bool HasUnstaged(GitChange change) => change.WorkTree != ' ';

    public static async Task<string> ReadAsync(string root, GitChange change, GitDiffKind kind, CancellationToken token)
    {
        bool staged = kind == GitDiffKind.Staged;
        if (staged ? !HasStaged(change) : !HasUnstaged(change)) return "";

        char status = staged ? change.Index : change.WorkTree;
        string path = RelativePath(root, change.Path);
        bool untracked = status == '?';
        List<string> args = [];
        if (!staged) args.AddRange(await FilterOverridesAsync(root, token).ConfigureAwait(false));
        args.AddRange(["diff", "--patch", "--no-ext-diff", "--no-textconv", "--no-color", "--no-relative",
            "--word-diff=none", "--src-prefix=a/", "--dst-prefix=b/", "--ignore-submodules=dirty", "--submodule=short"]);
        if (staged) args.Add("--cached");
        if (untracked) args.Add("--no-index");
        if (status is 'R' or 'C') args.Add("--find-renames");
        args.Add("--");
        if (untracked) args.Add("/dev/null");
        if (status is 'R' or 'C' && change.OriginalPath != null) args.Add(RelativePath(root, change.OriginalPath));
        args.Add(path);
        return await GitWorkspace.RunAsync(root, args, token, PreviewLimit, allowChanges: untracked).ConfigureAwait(false);
    }

    internal static async Task<string[]> FilterOverridesAsync(string root, CancellationToken token)
    {
        // Git can apply clean filters when comparing files in the worktree to the index.
        // Read key names only, then disable each configured filter before reading worktree data.
        string output = await GitWorkspace.RunAsync(root,
            ["config", "--null", "--name-only", "--get-regexp", @"^filter\..*\.(clean|process|required)$"],
            token, PreviewLimit, allowChanges: true).ConfigureAwait(false);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(key => key[..key.LastIndexOf('.')]).Distinct(StringComparer.Ordinal)
            .SelectMany(filter => new[] { "-c", filter + ".clean=", "-c", filter + ".process=", "-c", filter + ".required=false" })
            .ToArray();
    }

    static string RelativePath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        if (relative is "." or ".." || Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new IOException("The Git path is outside the worktree.");
        relative = relative.Replace(Path.DirectorySeparatorChar, '/');
        return relative == "-" ? "./-" : relative;
    }
}
