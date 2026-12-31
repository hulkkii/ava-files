namespace AvaFiles.Core;

public static partial class SearchService
{
    /// <summary>Searches existing local files reported by Git for the whole worktree.</summary>
    public static IEnumerable<SearchHit> RunChangedFiles(SearchOptions options, GitWorkspace workspace,
        CancellationToken token, SearchCoverage coverage)
    {
        token.ThrowIfCancellationRequested();
        return options.Query.Length == 0 ? [] : RunEntries(options,
            stop => EnumerateChangedFiles(workspace, options.IncludeHidden, stop, coverage), token, coverage);
    }

    /// <summary>Enumerates Git's changed files without traversing unrelated directories.</summary>
    public static IEnumerable<FileInfo> EnumerateChangedFiles(GitWorkspace workspace, bool includeHidden,
        CancellationToken token, SearchCoverage coverage)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var directories = new Dictionary<string, bool>(comparer);
        foreach (var change in workspace.Changes)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(change.Path);
            if (!DirectoryAllowed(file.Directory))
                continue;
            if (AttributesAllowed(file, directory: false))
                yield return file;
        }

        bool DirectoryAllowed(DirectoryInfo? directory)
        {
            if (directory == null) return false;
            if (comparer.Equals(directory.FullName, workspace.Root)) return true;
            if (directories.TryGetValue(directory.FullName, out bool allowed)) return allowed;
            allowed = DirectoryAllowed(directory.Parent) && AttributesAllowed(directory, directory: true);
            directories.Add(directory.FullName, allowed);
            return allowed;
        }

        bool AttributesAllowed(FileSystemInfo entry, bool directory)
        {
            if (!includeHidden && HiddenItems.IsHidden(entry.Name, 0)) return false;
            try
            {
                var attributes = File.GetAttributes(entry.FullName);
                return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
                    ((attributes & FileAttributes.Directory) != 0) == directory &&
                    (includeHidden || (attributes & FileAttributes.Hidden) == 0);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A deleted or moved file has no on-disk contents to search.
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                coverage.UnreadableEntries++;
                return false;
            }
        }
    }
}
