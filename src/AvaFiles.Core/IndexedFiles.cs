using System.IO.Enumeration;

namespace AvaFiles.Core;

/// <summary>Validates an index reply against the requested folder and the rules used by the local scanner.</summary>
public static class IndexedFiles
{
    public static IEnumerable<FileInfo> InScope(IEnumerable<string> paths, SearchOptions options, CancellationToken token,
        SearchCoverage? coverage = null) => Filter(paths, options, token, coverage, folders: false).Cast<FileInfo>();

    /// <summary>The folders of an index reply that a folder scan would visit: below the root, visible and not ignored.</summary>
    public static IEnumerable<DirectoryInfo> FoldersInScope(IEnumerable<string> paths, SearchOptions options, CancellationToken token,
        SearchCoverage? coverage = null) => Filter(paths, options, token, coverage, folders: true).Cast<DirectoryInfo>();

    static IEnumerable<FileSystemInfo> Filter(IEnumerable<string> paths, SearchOptions options, CancellationToken token,
        SearchCoverage? coverage, bool folders)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Root));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        // A null rule set means this directory is outside Git, or ignored files are explicitly included.
        var directories = new Dictionary<string, (bool Allowed, HashSet<string>? Rules)>(comparer);
        var rootRules = RepositoryFiles.RootRules(root, options.IncludeIgnored, options.UnfilteredRepositories, token);
        directories[root] = (Eligible(new DirectoryInfo(root), false), rootRules);
        var seen = new HashSet<string>(comparer);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path)) continue;
            if (folders)
            {
                DirectoryInfo folder;
                try { folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(path)); }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { continue; }
                var below = Path.GetRelativePath(root, folder.FullName);
                if (Path.IsPathRooted(below) || below == "." || below == ".." ||
                    below.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                if (!FileSystemName.MatchesSimpleExpression(string.IsNullOrEmpty(options.Glob) ? "*" : options.Glob, folder.Name, !options.MatchCase)
                    || !seen.Add(folder.FullName)) continue;
                // The folder's own visibility and ignore rules are checked as part of its chain.
                if (ResolveDirectory(folder).Allowed) yield return folder;
                continue;
            }
            FileInfo file;
            try { file = new FileInfo(path); }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { continue; }
            var relative = Path.GetRelativePath(root, file.FullName);
            if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            if (!FileSystemName.MatchesSimpleExpression(string.IsNullOrEmpty(options.Glob) ? "*" : options.Glob, file.Name, !options.MatchCase)
                || !seen.Add(file.FullName) || file.Directory == null) continue;
            var parent = ResolveDirectory(file.Directory);
            if (!parent.Allowed || parent.Rules != null && file.Name == ".git") continue;
            bool eligible = Eligible(file, !options.IncludeHidden);
            if (parent.Rules?.Contains(file.FullName) == true) { if (eligible) coverage?.SkipIgnored(file.FullName); }
            else if (eligible) yield return file;
        }

        (bool Allowed, HashSet<string>? Rules) ResolveDirectory(DirectoryInfo directory)
        {
            // Validate each ancestor once, from the known root toward the candidate.
            var pending = new Stack<DirectoryInfo>();
            while (!directories.ContainsKey(directory.FullName))
            {
                if (directory.Parent == null) return (false, null);
                pending.Push(directory);
                directory = directory.Parent;
            }
            var state = directories[directory.FullName];
            while (pending.TryPop(out var child))
            {
                token.ThrowIfCancellationRequested();
                bool eligible = state.Allowed && !(state.Rules != null && child.Name == ".git") && Eligible(child, !options.IncludeHidden);
                bool ignored = eligible && state.Rules?.Contains(child.FullName) == true;
                if (ignored) coverage?.SkipIgnored(child.FullName); // Once per ignored folder: its state is cached.
                state.Allowed = eligible && !ignored;
                if (state.Allowed && !options.IncludeIgnored && RepositoryFiles.IsRoot(child.FullName))
                {
                    // A nested repository Git refuses to read is skipped, as in the folder scan.
                    state.Allowed = RepositoryFiles.TryNestedRules(child.FullName, options.UnfilteredRepositories, token, coverage, out var rules);
                    state.Rules = rules;
                }
                directories[child.FullName] = state;
            }
            return state;
        }
    }

    static bool Eligible(FileSystemInfo item, bool skipHidden)
    {
        try
        {
            if (!item.Exists) return false;
            var attrs = item.Attributes;
            return (attrs & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
                !(skipHidden && (item.Name.StartsWith('.') || attrs.HasFlag(FileAttributes.Hidden)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
