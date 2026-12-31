using System.Diagnostics;
using System.IO.Enumeration;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

internal interface IEverythingIndex
{
    EverythingReply Query(string search, int maxResults, TimeSpan timeout, CancellationToken token);
    /// <summary>A cheap check that the index can answer, used while the user hasn't chosen to use Everything or not.</summary>
    bool IsRunning => true;
}

internal sealed record EverythingReply(string[] Paths, bool Capped = false, string? Error = null)
{
    internal static EverythingReply Unavailable(string reason) => new([], Error: reason);
}

internal static class EverythingSearch
{
    internal static readonly TimeSpan IndexTimeout = TimeSpan.FromSeconds(2);
    internal const int PickerLimit = 100;
    // Folders are listed before files, so cap them to leave room for file hits.
    internal const int PickerFolderLimit = 30;
    private const int CandidateLimit = 4096;
    private const int DocumentLimit = 500;
    private const int DocumentBatchSize = 32;
    private const int MaxQueryLength = 16_000;
    private static readonly TimeSpan DocumentTimeout = TimeSpan.FromSeconds(12);
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm", ".xlsb", ".ppt", ".pptx", ".pptm"
    };

    internal sealed class Coverage
    {
        internal string? Candidates { get; set; }
        internal string? Documents { get; set; }
        internal string Summary => string.Join(" · ", new[] { Candidates, Documents }.OfType<string>());
    }

    // Quoted terms preserve spaces and operators. Reject constructs whose interpretation
    // can vary across Everything versions, such as quotes, wildcards, and character entities.
    private static string? Quote(string text) =>
        text.Length > 0 && !text.Any(char.IsControl) && text.IndexOfAny(['"', '*', '?', '[', ']']) < 0 &&
        !(text.Contains('&') && text.LastIndexOf(':') > text.IndexOf('&')) ? $"\"{text}\"" : null;

    /// <summary>Builds the Go to query for files, or for folders when <paramref name="folders"/> is set.</summary>
    internal static string? PickerQuery(string text, bool folders = false)
    {
        if (text.Length > 512) return null;
        string?[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Quote).ToArray();
        if (words.Length == 0 || words.Any(word => word == null)) return null;
        // Hidden items are left out afterwards by IsPickerEntry. An attrib: filter here makes Everything read the attributes
        // of every match from disk when its index has none, which can take many seconds for a short word.
        return $"{(folders ? "folder:" : "file:")} {string.Join(" ", words)}";
    }

    internal static string? FolderQuery(string root, string glob)
    {
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (Quote(prefix) is not { } scope || scope.Length > MaxQueryLength) return null;
        // A terminal literal extension is compatible with Ava Files' simple glob matcher.
        int lastDot = glob.LastIndexOf('.');
        string extension = lastDot >= 0 ? glob[(lastDot + 1)..] : "";
        return extension.Length is > 0 and <= 32 && extension.All(char.IsAsciiLetterOrDigit)
            ? $"file: {scope} ext:{extension}" : $"file: {scope}";
    }

    internal static bool IsPickerEntry(string path, bool includeHidden, bool folder = false)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        if (OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'))
            return false;
        try
        {
            for (var entry = new FileInfo(path) as FileSystemInfo; entry != null;
                entry = entry is FileInfo file ? file.Directory : ((DirectoryInfo)entry).Parent)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    (!includeHidden && HiddenItems.IsHidden(entry.Name, entry.Attributes)))
                    return false;
            }
            return folder ? Directory.Exists(path) : File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static IEnumerable<SearchHit> Run(SearchOptions options, IEverythingIndex index,
        SearchCoverage coverage, Coverage feedback, CancellationToken token)
    {
        var query = FolderQuery(options.Root, options.Glob);
        var reply = query == null ? EverythingReply.Unavailable("Folder path cannot be queried safely")
            : index.Query(query, CandidateLimit, IndexTimeout, token);
        token.ThrowIfCancellationRequested();

        if (reply.Error != null || reply.Paths.Length == 0)
        {
            feedback.Candidates = reply.Error ?? "No indexed files in this scope. Searched the folder directly";
            feedback.Documents = "PDF and Office search skipped";
            foreach (var hit in SearchService.Run(options, token, coverage)) yield return hit;
            yield break;
        }

        feedback.Candidates = reply.Capped ? "Everything candidate limit reached. Text scan includes the full folder"
            : "Searched indexed files in this folder";
        // The candidates are files only, so a names-and-contents search asks the index for matching folders too.
        if (options.AlsoNames)
            foreach (var hit in FolderNames(options, index, coverage, feedback, token))
                yield return hit;

        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var documents = new List<string>();
        var textMatches = new HashSet<string>(comparer);
        string? phrase = options.Regex || options.Query.Length > 1024 ? null : Quote(options.Query);
        if (phrase == null)
            feedback.Documents = "PDF and Office search requires a supported literal phrase";

        bool documentsLimited = false;
        foreach (var hit in SearchService.RunContentFiles(options, Files, token, coverage))
        {
            // A name hit doesn't say the text matched, so the document query still runs for that file.
            if (!hit.IsNameMatch && DocumentExtensions.Contains(Path.GetExtension(hit.Path))) textMatches.Add(hit.Path);
            yield return hit;
        }

        if (phrase == null) yield break;

        var timer = Stopwatch.StartNew();
        feedback.Documents = "PDF and Office coverage depends on the Everything index and installed IFilters";
        foreach (var batch in DocumentBatches(documents))
        {
            token.ThrowIfCancellationRequested();
            var remaining = DocumentTimeout - timer.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                feedback.Documents = "PDF and Office search timed out. Document results are partial";
                yield break;
            }

            string paths = string.Join('|', batch.Select(path => $"filelist:{Quote(path)}"));
            var result = index.Query($"file: <{paths}> {(options.MatchCase ? "case:" : "")}content:{phrase}",
                batch.Count, remaining, token);
            token.ThrowIfCancellationRequested();
            if (result.Error != null)
            {
                feedback.Documents = $"{result.Error}. Document results are partial";
                yield break;
            }

            var matches = result.Paths.ToHashSet(comparer);
            foreach (var path in batch)
            {
                token.ThrowIfCancellationRequested();
                if (matches.Contains(path) && !textMatches.Contains(path) && File.Exists(path))
                    yield return new SearchHit(path, false, null, null) { IsDocumentMatch = true };
            }
            documentsLimited |= result.Capped;
        }

        if (documentsLimited)
            feedback.Documents = "PDF and Office search was limited. Narrow the folder or file pattern for more coverage";

        IEnumerable<FileInfo> Files(CancellationToken stop)
        {
            foreach (var file in Candidates(stop))
            {
                if (phrase != null && DocumentExtensions.Contains(file.Extension) &&
                    SearchService.IsContentCandidate(file, options.LargeFiles))
                {
                    if (documents.Count < DocumentLimit && file.FullName.Length < MaxQueryLength - 2048 &&
                        Quote(file.FullName) != null && !file.FullName.Contains('|'))
                        documents.Add(file.FullName);
                    else
                        documentsLimited = true;
                }

                yield return file;
            }
        }

        IEnumerable<FileInfo> Candidates(CancellationToken stop)
        {
            HashSet<string>? indexedPaths = reply.Capped ? new(comparer) : null;
            foreach (var file in IndexedFiles.InScope(reply.Paths, options, stop, coverage))
            {
                indexedPaths?.Add(file.FullName);
                yield return file;
            }
            if (indexedPaths == null) yield break;
            foreach (var entry in SearchService.EnumerateEntries(options.Root, options.IncludeHidden, options.IncludeIgnored, stop, coverage, options.UnfilteredRepositories))
                if (entry is FileInfo file && !indexedPaths.Contains(file.FullName) &&
                    FileSystemName.MatchesSimpleExpression(options.Glob, file.Name, !options.MatchCase))
                    yield return file;
        }
    }

    /// <summary>Name hits for indexed folders below the root, filtered by the same rules as a folder scan.</summary>
    private static IEnumerable<SearchHit> FolderNames(SearchOptions options, IEverythingIndex index,
        SearchCoverage coverage, Coverage feedback, CancellationToken token)
    {
        string prefix = Path.EndsInDirectorySeparator(options.Root) ? options.Root : options.Root + Path.DirectorySeparatorChar;
        if (Quote(prefix) is not { } scope) yield break;
        // A literal query narrows the reply; the local match below decides, so a regex query lists every folder in scope.
        string? term = options.Regex || options.Query.Length > 1024 ? null : Quote(options.Query);
        var reply = index.Query($"folder: {scope}{(term == null ? "" : " " + term)}", CandidateLimit, IndexTimeout, token);
        token.ThrowIfCancellationRequested();
        if (reply.Error != null)
        {
            feedback.Candidates += $". Folder names skipped: {reply.Error}";
            yield break;
        }
        if (reply.Capped) feedback.Candidates += ". Folder names reached the Everything limit";
        // Ignored folders were already counted by the file pass.
        foreach (var hit in SearchService.RunNames(options, IndexedFiles.FoldersInScope(reply.Paths, options, token), token, coverage))
            yield return hit;
    }

    private static IEnumerable<List<string>> DocumentBatches(IEnumerable<string> paths)
    {
        var batch = new List<string>();
        int length = 0;
        foreach (var path in paths)
        {
            int termLength = path.Length + 12;
            if (batch.Count == DocumentBatchSize || length + termLength > MaxQueryLength - 2048)
            {
                yield return batch;
                batch = [];
                length = 0;
            }
            batch.Add(path);
            length += termLength;
        }
        if (batch.Count > 0) yield return batch;
    }
}
