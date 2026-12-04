using System.IO.Enumeration;

namespace AvaFiles.Core;

public static partial class SearchService
{
    private const long MaxLargeArchiveMemberBytes = 128L * 1024 * 1024;

    public static IEnumerable<(SearchHit Hit, ArchiveItem Item)> RunArchive(
        SearchOptions options, CancellationToken token, SearchCoverage coverage)
    {
        token.ThrowIfCancellationRequested();
        if (options.Query.Length == 0) yield break;

        var root = ArchiveLocation.Parse(options.Root);
        var pattern = new SearchPattern(options, coverage);
        var glob = options.Glob.Length == 0 ? "*" : options.Glob;
        using var archive = new ZipFolder(root.ArchivePath, token);
        ContentBuffers? buffers = null;
        long remaining = ZipFolder.MaxSearchBytes;

        foreach (var item in archive.Descendants(root.MemberPath, options.IncludeHidden, token))
        {
            if (!FileSystemName.MatchesSimpleExpression(glob, item.Location.Name, ignoreCase: !options.MatchCase))
                continue;

            if (!options.Contents || options.AlsoNames)
            {
                if (pattern.TryFindMatch(item.Location.Name, out int index) && index >= 0)
                    yield return (new SearchHit(item.Location.ToString(), item.IsDirectory, null, null) { IsNameMatch = options.Contents }, item);
                if (!options.Contents) continue;
            }

            if (item.IsDirectory || item.Bytes == 0) continue;
            if (!options.LargeFiles && item.Bytes > MaxFileBytes)
            {
                coverage.LargeFilesSkipped++;
                continue;
            }
            long allowance = Math.Max(item.Bytes, item.CompressedBytes);
            if (allowance > MaxLargeArchiveMemberBytes || allowance > remaining)
            {
                coverage.ArchiveReadLimitReached = true;
                continue;
            }

            using var stream = TryOpenArchiveMember(archive, item.Location.MemberPath, coverage);
            if (stream is null) continue;
            coverage.OpenedFiles++;
            remaining -= allowance;
            buffers ??= new ContentBuffers();
            foreach (var hit in SearchText(stream, item.Location.ToString(), item.Bytes, pattern, buffers, token, coverage))
                yield return (hit, item);
        }
    }

    private static Stream? TryOpenArchiveMember(ZipFolder archive, string memberPath, SearchCoverage coverage)
    {
        try { return archive.OpenArchiveMember(memberPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            coverage.UnreadableEntries++;
            return null;
        }
    }
}
