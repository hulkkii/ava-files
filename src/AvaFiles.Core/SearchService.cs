using System.IO.Enumeration;
using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace AvaFiles.Core;

/// <summary>Options for searching the entries below a directory.</summary>
/// <param name="Root">The directory to search.</param>
/// <param name="Query">A substring or regular expression. An empty query returns no hits.</param>
/// <param name="Contents">Search file contents when true and entry names when false.</param>
/// <param name="MatchCase">Use case-sensitive matching for the query and glob.</param>
/// <param name="Regex">Interpret the query as a .NET regular expression.</param>
/// <param name="Glob">A wildcard filter on each result's basename. Supports * and ?. An empty glob uses *.</param>
/// <param name="LargeFiles">Include files larger than 16 MiB in content searches.</param>
/// <param name="IncludeHidden">Include dot-prefixed entries and entries with the Hidden attribute.</param>
/// <param name="IncludeIgnored">Search every repository without its Git ignore rules.</param>
/// <param name="UnfilteredRepositories">
/// Nested repositories to search without ignore rules, typically ones Git refused to read in an earlier search.
/// </param>
/// <param name="AlsoNames">
/// With <paramref name="Contents"/>, also match entry names. A file whose name matches yields its name hit before its content hits.
/// </param>
public record SearchOptions(
    string Root, string Query, bool Contents, bool MatchCase = false,
    bool Regex = false, string Glob = "*", bool IncludeHidden = false, bool LargeFiles = false, bool IncludeIgnored = false,
    IReadOnlySet<string>? UnfilteredRepositories = null, bool AlsoNames = false);

/// <summary>A nested repository left out of a search because Git could not read its ignore rules.</summary>
public sealed record SkippedRepository(string Path, string Reason);

/// <summary>A match with an absolute path and, for content hits, a 1-based line and snippet.
/// Match and snippet offsets are zero-based UTF-16 positions in the original line.</summary>
public record SearchHit(string Path, bool IsDirectory, int? Line, string? Snippet)
{
    public int SnippetStart { get; init; }
    public int MatchStart { get; init; }
    public int MatchLength { get; init; }
    public bool IsDocumentMatch { get; init; }
    /// <summary>In a search of names and contents, the entry's name matched rather than a line in the file.</summary>
    public bool IsNameMatch { get; init; }
}

public sealed class SearchCoverage
{
    public int OpenedFiles { get; internal set; }
    public int LargeFilesSkipped { get; internal set; }
    public int UnreadableEntries { get; internal set; }
    public int IncompleteFiles { get; internal set; }
    public int LongLines { get; internal set; }
    public int RegexTimeouts { get; internal set; }
    public bool ArchiveReadLimitReached { get; internal set; }
    readonly List<SkippedRepository> skippedRepositories = [];
    /// <summary>Nested repositories left out because Git could not read their ignore rules, in traversal order.</summary>
    public IReadOnlyList<SkippedRepository> SkippedRepositories => skippedRepositories;
    internal void Skip(string path, string reason)
    {
        if (!skippedRepositories.Any(repo => repo.Path == path)) skippedRepositories.Add(new(path, reason));
    }

    readonly List<string> ignoredExamples = [];
    int ignoredEntries;
    /// <summary>Files and folders left out by Git ignore rules. An ignored folder counts once, not per file inside it.</summary>
    public int IgnoredEntries => Volatile.Read(ref ignoredEntries);
    /// <summary>The first few ignored paths, in traversal order.</summary>
    public IReadOnlyList<string> IgnoredExamples { get { lock (ignoredExamples) return ignoredExamples.ToArray(); } }
    internal void SkipIgnored(string path)
    {
        Interlocked.Increment(ref ignoredEntries);
        lock (ignoredExamples) if (ignoredExamples.Count < 3) ignoredExamples.Add(path);
    }
}

public static partial class SearchService
{
    private const int MaxFileBytes = 16 * 1024 * 1024;
    private const int MaxLineLength = 32 * 1024;
    private const int MaxSnippetLength = 240;
    private const int ReadBufferSize = 4096;
    // Unicode control characters except the four whitespace characters accepted in text.
    private static readonly SearchValues<char> BinaryControls = SearchValues.Create(
        string.Concat(Enumerable.Range(0, 160).Select(n => (char)n)
            .Where(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n' or '\f'))));

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);
    // Invalid bytes decode to U+FFFD, as in the preview, so a legacy-encoded file such as Windows-1252 is still searched
    // past its first non-ASCII byte. Binary files are caught by their control characters instead.
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

    // Test UTF-32 before UTF-16 because their little-endian BOMs share a prefix.
    private static readonly Encoding[] BomEncodings =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        Utf8,
    ];

    private static readonly EnumerationOptions Enumeration = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    /// <summary>Streams matches in filesystem order. Enumerate on a background thread.</summary>
    /// <remarks>
    /// The root itself is excluded. Globs filter hits and do not prune traversal.
    /// Hidden directories are pruned unless requested. Symbolic links and other reparse points
    /// are skipped, including a reparse point passed as the root. Unreadable entries are skipped.
    ///
    /// Content search defaults to files up to 16 MiB. LargeFiles removes the size limit. It accepts UTF-8 and BOM-marked UTF-16 and
    /// UTF-32. A block with invalid encoding or a control character other than tab, CR, LF or
    /// form feed stops the current file. Any hits yielded before that block are kept.
    /// Each matching line yields one hit. Lines longer than 32,768 UTF-16 code units are skipped.
    /// Snippets contain up to 240 UTF-16 code units around the first match.
    /// A 50 ms regex timeout skips the current name or the rest of the current file.
    /// Cancellation is checked between entry reads, content blocks and regex evaluations.
    /// A blocking filesystem call must return before enumeration can observe cancellation.
    /// </remarks>
    /// <exception cref="ArgumentException">The root path or regex syntax is invalid.</exception>
    /// <exception cref="OperationCanceledException">The cancellation token was canceled.</exception>
    public static IEnumerable<SearchHit> Run(SearchOptions options, CancellationToken token, SearchCoverage? coverage = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Query);
        ArgumentNullException.ThrowIfNull(options.Glob);
        token.ThrowIfCancellationRequested();
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Root));
        if (options.Query.Length == 0)
            yield break;

        coverage ??= new();
        var entries = EnumerateEntries(root, options.IncludeHidden, options.IncludeIgnored, token, coverage, options.UnfilteredRepositories);
        foreach (var hit in RunEntries(options, entries, token, coverage))
            yield return hit;
    }

    static IEnumerable<SearchHit> RunEntries(SearchOptions options, IEnumerable<FileSystemInfo> candidates,
        CancellationToken token, SearchCoverage coverage)
    {
        var glob = options.Glob.Length == 0 ? "*" : options.Glob;
        var entries = candidates.Where(entry =>
            FileSystemName.MatchesSimpleExpression(glob, entry.Name, ignoreCase: !options.MatchCase));

        if (options.Contents)
        {
            IEnumerable<FileSystemInfo> scanned = options.AlsoNames ? entries : entries.OfType<FileInfo>();
            foreach (var hit in ScanEntries(options, scanned, token, coverage))
                yield return hit;
            yield break;
        }

        var pattern = new SearchPattern(options, coverage);
        foreach (var entry in entries)
        {
            if (pattern.MatchesName(entry.Name))
            {
                token.ThrowIfCancellationRequested();
                yield return new SearchHit(entry.FullName, entry is DirectoryInfo, null, null);
            }
        }
    }

    /// <summary>Name hits, marked as such, for entries already filtered by scope, visibility, ignore rules, and glob.</summary>
    public static IEnumerable<SearchHit> RunNames(SearchOptions options,
        IEnumerable<FileSystemInfo> entries, CancellationToken token, SearchCoverage coverage)
    {
        token.ThrowIfCancellationRequested();
        if (options.Query.Length == 0) yield break;
        var pattern = new SearchPattern(options, coverage);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (pattern.MatchesName(entry.Name))
                yield return new SearchHit(entry.FullName, entry is DirectoryInfo, null, null) { IsNameMatch = true };
        }
    }

    /// <summary>
    /// Scans an ordered sequence of files already filtered by scope, visibility, ignore rules, and glob.
    /// With <see cref="SearchOptions.AlsoNames"/>, a file whose name matches yields a name hit before its content hits.
    /// </summary>
    public static IEnumerable<SearchHit> RunContentFiles(SearchOptions options,
        IEnumerable<FileInfo> files, CancellationToken token, SearchCoverage coverage) => ScanEntries(options, files, token, coverage);

    static IEnumerable<SearchHit> ScanEntries(SearchOptions options,
        IEnumerable<FileSystemInfo> entries, CancellationToken token, SearchCoverage coverage)
    {
        token.ThrowIfCancellationRequested();
        if (options.Query.Length == 0) yield break;
        var pattern = new SearchPattern(options, coverage);
        ContentBuffers? buffers = null;
        foreach (var entry in entries)
        {
            if (options.AlsoNames && pattern.MatchesName(entry.Name))
            {
                token.ThrowIfCancellationRequested();
                yield return new SearchHit(entry.FullName, entry is DirectoryInfo, null, null) { IsNameMatch = true };
            }
            if (entry is not FileInfo file) continue;
            buffers ??= new ContentBuffers();
            foreach (var hit in SearchFile(file, pattern, buffers, options.LargeFiles, token, coverage))
                yield return hit;
        }
    }

    /// <summary>Walks the entries below a folder, applying hidden-entry and Git ignore rules.</summary>
    /// <remarks>
    /// A nested repository whose ignore rules Git cannot read is skipped and recorded in
    /// <see cref="SearchCoverage.SkippedRepositories"/>, unless it is listed in <paramref name="unfiltered"/>.
    /// Failing rules for the repository that holds the root still throw <see cref="GitIgnoreRulesException"/>.
    /// </remarks>
    public static IEnumerable<FileSystemInfo> EnumerateEntries(
        string root, bool includeHidden, bool includeIgnored, CancellationToken token, SearchCoverage coverage,
        IReadOnlySet<string>? unfiltered = null)
    {
        var ignored = RepositoryFiles.RootRules(root, includeIgnored, unfiltered, token);
        var rootEntries = OpenDirectory(root, coverage);
        if (rootEntries is null)
            yield break;

        var directories = new Stack<(IEnumerator<FileSystemInfo> Entries, HashSet<string>? Ignored)>();
        directories.Push((rootEntries, ignored));
        try
        {
            while (directories.TryPeek(out var directory))
            {
                token.ThrowIfCancellationRequested();
                var entries = directory.Entries;
                if (!TryMoveNext(entries, coverage))
                {
                    directories.Pop().Entries.Dispose();
                    continue;
                }

                var entry = entries.Current;
                bool hidden = HiddenItems.IsHidden(entry.Name, entry.Attributes);
                if (directory.Ignored != null && (entry.Name == ".git" || directory.Ignored.Contains(entry.FullName)))
                {
                    // Hidden entries the search leaves out anyway don't count as ignored.
                    if (entry.Name != ".git" && (includeHidden || !hidden)) coverage.SkipIgnored(entry.FullName);
                    continue;
                }
                if (!includeHidden && hidden) continue;

                yield return entry;

                token.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo)
                {
                    var childIgnore = directory.Ignored;
                    if (!includeIgnored && RepositoryFiles.IsRoot(entry.FullName) &&
                        !RepositoryFiles.TryNestedRules(entry.FullName, unfiltered, token, coverage, out childIgnore))
                        continue;
                    if (OpenDirectory(entry.FullName, coverage) is { } children)
                        directories.Push((children, childIgnore));
                }
            }
        }
        finally
        {
            while (directories.TryPop(out var directory))
                directory.Entries.Dispose();
        }
    }

    private static IEnumerator<FileSystemInfo>? OpenDirectory(string path, SearchCoverage coverage)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return null;

            return new DirectoryInfo(path).EnumerateFileSystemInfos("*", Enumeration).GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            coverage.UnreadableEntries++;
            return null;
        }
    }

    private static bool TryMoveNext(IEnumerator<FileSystemInfo> entries, SearchCoverage coverage)
    {
        try
        {
            return entries.MoveNext();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            coverage.UnreadableEntries++;
            return false;
        }
    }

    private static IEnumerable<SearchHit> SearchFile(
        FileInfo file, SearchPattern pattern, ContentBuffers buffers, bool largeFiles, CancellationToken token, SearchCoverage coverage)
    {
        token.ThrowIfCancellationRequested();
        using var stream = OpenTextCandidate(file, largeFiles, coverage, out var bytesRemaining);
        if (stream is null)
            yield break;

        foreach (var hit in SearchText(stream, file.FullName, bytesRemaining, pattern, buffers, token, coverage))
            yield return hit;
    }

    private static IEnumerable<SearchHit> SearchText(Stream stream, string path, long bytesRemaining,
        SearchPattern pattern, ContentBuffers buffers, CancellationToken token, SearchCoverage coverage)
    {
        Decoder? decoder = null;
        var lineNumber = 1;
        var lineLength = 0;
        var lineTooLong = false;
        var skipLf = false;

        while (bytesRemaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var charCount = ReadTextBlock(stream, buffers, ref decoder, ref bytesRemaining);
            if (charCount < 0) { coverage.IncompleteFiles++; yield break; }

            int index = 0;
            while (index < charCount)
            {
                if (skipLf && buffers.Chars[index] == '\n') index++;
                skipLf = false;
                if (index == charCount) break;

                int end = buffers.Chars.AsSpan(index, charCount - index).IndexOfAny('\r', '\n');
                int length = end < 0 ? charCount - index : end;
                if (!lineTooLong && length > MaxLineLength - lineLength)
                {
                    lineTooLong = true;
                    coverage.LongLines++;
                }

                // Most lines fit inside one block. Search those directly in the decode buffer.
                // Keep only fragments that must survive a read, or finish a previous fragment.
                bool buffered = lineLength > 0 || end < 0;
                if (!lineTooLong && buffered)
                {
                    buffers.Chars.AsSpan(index, length).CopyTo(buffers.Line.AsSpan(lineLength));
                    lineLength += length;
                }
                if (end < 0) break;

                token.ThrowIfCancellationRequested();
                if (!lineTooLong)
                {
                    var line = buffered ? buffers.Line.AsSpan(0, lineLength) : buffers.Chars.AsSpan(index, length);
                    if (!pattern.TryFindMatch(line, out var match)) yield break;
                    if (match.Index >= 0)
                    {
                        token.ThrowIfCancellationRequested();
                        yield return CreateContentHit(path, lineNumber, line, match);
                    }
                }
                index += length;
                skipLf = buffers.Chars[index++] == '\r';
                lineNumber++;
                lineLength = 0;
                lineTooLong = false;
            }
        }

        token.ThrowIfCancellationRequested();
        if (!lineTooLong && lineLength > 0 &&
            pattern.TryFindMatch(buffers.Line.AsSpan(0, lineLength), out var lastMatch) && lastMatch.Index >= 0)
        {
            token.ThrowIfCancellationRequested();
            yield return CreateContentHit(path, lineNumber, buffers.Line.AsSpan(0, lineLength), lastMatch);
        }
    }

    private static FileStream? OpenTextCandidate(FileInfo file, bool largeFiles, SearchCoverage coverage, out long bytesRemaining)
    {
        bytesRemaining = 0;
        FileStream? stream = null;
        try
        {
            long candidateLength = ContentCandidateLength(file);
            if (candidateLength <= 0) return null;

            if (!largeFiles && candidateLength > MaxFileBytes) { coverage.LargeFilesSkipped++; return null; }

            // Checking length before open also skips zero-length special files such as POSIX FIFOs.
            stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);
            var length = stream.Length;
            if (length <= 0 || (!largeFiles && length > MaxFileBytes))
                return null;

            coverage.OpenedFiles++;
            bytesRemaining = length;
            return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            coverage.UnreadableEntries++;
            return null;
        }
        finally
        {
            if (bytesRemaining == 0)
                stream?.Dispose();
        }
    }

    public static bool IsContentCandidate(FileInfo file, bool largeFiles)
    {
        try
        {
            long length = ContentCandidateLength(file);
            return length > 0 && (largeFiles || length <= MaxFileBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static long ContentCandidateLength(FileInfo file)
    {
        file.Refresh();
        return (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 ? file.Length : 0;
    }

    private static int ReadTextBlock(
        Stream stream, ContentBuffers buffers, ref Decoder? decoder, ref long bytesRemaining)
    {
        try
        {
            var bytes = buffers.Bytes.AsSpan(0, (int)Math.Min(bytesRemaining, buffers.Bytes.Length));
            var count = decoder is null
                ? stream.ReadAtLeast(bytes, Math.Min(4, bytes.Length), throwOnEndOfStream: false)
                : stream.Read(bytes);
            bytesRemaining = count == 0 ? 0 : bytesRemaining - count;

            var data = bytes[..count];
            if (decoder is null)
            {
                decoder = DetectEncoding(data, out var bomLength).GetDecoder();
                data = data[bomLength..];
            }

            var charCount = decoder.GetChars(data, buffers.Chars, flush: bytesRemaining == 0);
            if (buffers.Chars.AsSpan(0, charCount).ContainsAny(BinaryControls)) return -1;

            return charCount;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return -1;
        }
    }

    private static Encoding DetectEncoding(ReadOnlySpan<byte> prefix, out int bomLength)
    {
        foreach (var encoding in BomEncodings)
        {
            if (prefix.StartsWith(encoding.Preamble))
            {
                bomLength = encoding.Preamble.Length;
                return encoding;
            }
        }

        bomLength = 0;
        return Utf8;
    }

    private static SearchHit CreateContentHit(string path, int lineNumber, ReadOnlySpan<char> line, (int Index, int Length) match)
    {
        var start = Math.Clamp(match.Index - MaxSnippetLength / 3, 0, Math.Max(0, line.Length - MaxSnippetLength));
        var end = Math.Min(start + MaxSnippetLength, line.Length);
        if (start > 0 && char.IsLowSurrogate(line[start]))
            start++;
        if (end < line.Length && char.IsLowSurrogate(line[end]))
            end--;

        return new SearchHit(path, false, lineNumber, new string(line[start..end]))
        {
            SnippetStart = start, MatchStart = match.Index, MatchLength = match.Length
        };
    }

    private sealed class ContentBuffers
    {
        public readonly byte[] Bytes = new byte[ReadBufferSize];
        public readonly char[] Chars = new char[Encoding.UTF8.GetMaxCharCount(ReadBufferSize)];
        public readonly char[] Line = new char[MaxLineLength];
    }

    private sealed class SearchPattern
    {
        private readonly string _query;
        private readonly StringComparison _comparison;
        private readonly Regex? _regex;

        readonly SearchCoverage coverage;
        public SearchPattern(SearchOptions options, SearchCoverage coverage)
        {
            this.coverage = coverage;
            _query = options.Query;
            _comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (options.Regex)
            {
                var flags = RegexOptions.CultureInvariant;
                if (!options.MatchCase)
                    flags |= RegexOptions.IgnoreCase;
                _regex = new Regex(_query, flags, RegexTimeout);
            }
        }

        public bool MatchesName(string name) => TryFindMatch(name, out var match) && match.Index >= 0;

        public bool TryFindMatch(ReadOnlySpan<char> text, out (int Index, int Length) match)
        {
            if (_regex is null)
            {
                match = (text.IndexOf(_query, _comparison), _query.Length);
                return true;
            }

            try
            {
                var matches = _regex.EnumerateMatches(text);
                match = matches.MoveNext() ? (matches.Current.Index, matches.Current.Length) : (-1, 0);
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                coverage.RegexTimeouts++;
                match = (-1, 0);
                return false;
            }
        }
    }
}
