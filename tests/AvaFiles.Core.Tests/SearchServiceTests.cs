using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class SearchServiceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ava-files-search-");

    [Fact]
    public void NameSearchFindsNestedFilesAndDirectories()
    {
        var file = Write("other/Needle.txt", "no match in the contents");
        var directory = Directory.CreateDirectory(Path.Combine(_root.FullName, "needle-folder"));
        Write("other/unrelated.txt", "needle in the contents");

        var hits = SearchService.Run(Options("needle"), CancellationToken.None)
            .OrderBy(hit => hit.IsDirectory)
            .ToArray();

        Assert.Equal(new[]
        {
            new SearchHit(file, false, null, null),
            new SearchHit(directory.FullName, true, null, null),
        }, hits);
    }

    [Fact]
    public void NamesAndContentsFindsNamesBeforeTheLinesOfTheSameFile()
    {
        var both = Write("a/needle.txt", "first\nthe needle line");
        var named = Write("b/Needle.md", "nothing here");
        var lines = Write("c/notes.txt", "a needle\nanother needle");
        var directory = Directory.CreateDirectory(Path.Combine(_root.FullName, "needles")).FullName;

        var hits = Search(Options("needle", contents: true) with { AlsoNames = true });

        Assert.Equal(new[] { both, directory, named }.Order(), hits.Where(hit => hit.IsNameMatch).Select(hit => hit.Path).Order().ToArray());
        Assert.All(hits.Where(hit => hit.IsNameMatch), hit => Assert.Null(hit.Line));
        Assert.Equal(new[] { (both, 2), (lines, 1), (lines, 2) },
            hits.Where(hit => !hit.IsNameMatch).Select(hit => (hit.Path, hit.Line!.Value)).Order().ToArray());
        int name = Array.FindIndex(hits, hit => hit.IsNameMatch && hit.Path == both);
        int line = Array.FindIndex(hits, hit => !hit.IsNameMatch && hit.Path == both);
        Assert.True(name >= 0 && name < line, "a file's name hit comes before its line hits");
        Assert.Equal(3, Search(Options("needle", contents: true)).Length);
    }

    [Fact]
    public void GlobFiltersBasenamesWithoutPruningDirectories()
    {
        Write("parent/Needle1.TXT", "");
        var match = Write("parent/needle2.txt", "");
        Write("parent/needle3.csv", "");
        Write("parent/needle12.txt", "");
        var options = Options("needle") with { Glob = "*?.txt", MatchCase = true };

        Assert.Equal(match, Assert.Single(Search(options with { Glob = "needle?.txt" })).Path);
        Assert.Equal(2, Search(options with { Glob = "needle?.txt", MatchCase = false }).Length);
        Assert.Equal(2, Search(options).Length);
    }

    [Fact]
    public void HiddenEntriesAndTheirDescendantsRequireOptIn()
    {
        bool windows = OperatingSystem.IsWindows();
        var hiddenFile = Write(windows ? "hidden-needle.txt" : ".needle.txt", "needle");
        var hiddenDescendant = Write(windows ? "cache/needle.txt" : ".cache/needle.txt", "needle");
        if (windows)
        {
            File.SetAttributes(hiddenFile, FileAttributes.Hidden);
            File.SetAttributes(Path.GetDirectoryName(hiddenDescendant)!, FileAttributes.Hidden);
        }
        var visible = Write("visible/needle.txt", "needle");
        var dotted = Write(".config/needle.txt", "needle");
        var gitInternal = Write(".git/needle.txt", "needle");
        var options = Options("needle", contents: true);

        // File Explorer shows a dot folder unless it has the Hidden attribute; .git stays hidden everywhere.
        var expected = HiddenItems.DotNamesHidden ? new[] { visible } : new[] { visible, dotted };
        Assert.True(Search(options).Select(hit => hit.Path).ToHashSet().SetEquals(expected));
        var paths = Search(options with { IncludeHidden = true }).Select(hit => hit.Path).ToHashSet();
        Assert.True(paths.SetEquals(new[] { hiddenFile, hiddenDescendant, visible, dotted, gitInternal }));
    }

    [Fact]
    public void ContentSearchReturnsOneHitPerLineWithMixedLineEndings()
    {
        var file = Write("nested/data.txt", "before\r\nNeedle needle\rbetween\nneedle at EOF");
        var options = Options("needle", contents: true) with { Glob = "*.txt" };
        Write("needle.csv", "needle");
        Write("needle.txt", "no match inside");

        Assert.Equal(new[]
        {
            new SearchHit(file, false, 2, "Needle needle") { MatchLength = 6 },
            new SearchHit(file, false, 4, "needle at EOF") { MatchLength = 6 },
        }, Search(options));

        options = options with { Query = "NEEDLE", MatchCase = true };
        Assert.Empty(Search(options));
    }

    [Fact]
    public void ContentSearchHandlesCrLfAndUtf8CharactersSplitAcrossReadBlocks()
    {
        var file = Write("blocks.txt", new string('a', 4095) + "\r\n" + new string('b', 4093) + "💡needle");

        var hit = Assert.Single(Search(Options("💡needle", contents: true)));

        Assert.Equal(file, hit.Path);
        Assert.Equal(2, hit.Line);
        Assert.EndsWith("💡needle", hit.Snippet);
    }

    [Fact]
    public void BlockSpanningLinesPreserveEmptyLinesAndReportEachOversizeLineOnce()
    {
        Write("lines.txt", new string('x', 4095) + "\r\n\r\n" + new string('y', 45000) + "\nend");
        var coverage = new SearchCoverage();
        var hits = SearchService.Run(Options("^$|^end$", contents: true) with { Regex = true }, default, coverage).ToArray();
        Assert.Equal(new int?[] { 2, 4 }, hits.Select(hit => hit.Line));
        Assert.Equal(1, coverage.LongLines);
    }

    [Theory]
    [InlineData('\u000B')]
    [InlineData('\u007F')]
    [InlineData('\u0085')]
    [InlineData('\u009F')]
    public void ControlCharactersStillTerminateTheFile(char control)
    {
        Write("binary.txt", $"needle\n{control}");
        Assert.Empty(Search(Options("needle", contents: true)));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public void ContentSearchRecognizesUnicodeByteOrderMarks(string encodingName)
    {
        var path = Path.Combine(_root.FullName, "input.txt");
        var encoding = Encoding.GetEncoding(encodingName);
        File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes("note\nÅngström 💡")]);

        Assert.Equal(new SearchHit(path, false, 2, "Ångström 💡") { MatchLength = "Ångström 💡".Length },
            Assert.Single(Search(Options("ångström 💡", contents: true))));
    }

    [Fact]
    public void InvalidUtf16AndBinaryControlsAreSkipped()
    {
        File.WriteAllBytes(Path.Combine(_root.FullName, "binary.txt"), [.. "needle\n"u8, 0x00]);
        File.WriteAllBytes(Path.Combine(_root.FullName, "broken-utf16.txt"),
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("needle\n"), 0x61]);
        var valid = Write("valid.txt", "needle\ttext");

        Assert.Equal(valid, Assert.Single(Search(Options("needle", contents: true))).Path);
    }

    [Fact]
    public void LegacyEncodedTextIsSearchedPastInvalidUtf8()
    {
        // "café" in Windows-1252 is not valid UTF-8.
        var file = Path.Combine(_root.FullName, "legacy.txt");
        File.WriteAllBytes(file, [.. "caf"u8, 0xE9, .. "\nneedle\n"u8, 0xFF, .. "\nneedle again\n"u8]);

        Assert.Equal<(string, int)>([(file, 2), (file, 4)], Search(Options("needle", contents: true)).Select(hit => (hit.Path, hit.Line ?? 0)));
    }

    [Fact]
    public void BinaryDataAfterTheFirstBlockDoesNotDiscardEarlierHits()
    {
        var file = Write("mixed.txt", "needle\n" + new string('a', 4089) + "\0\nneedle\n");

        Assert.Equal(new SearchHit(file, false, 1, "needle") { MatchLength = 6 },
            Assert.Single(Search(Options("needle", contents: true))));
    }

    [Fact]
    public void FileAndLineLimitsBoundContentSearchAndItsSnippets()
    {
        var oversized = Write("oversized.txt", "needle\n");
        using (var stream = File.OpenWrite(oversized))
            stream.SetLength(16 * 1024 * 1024 + 1);

        var lineAtLimit = new string('a', 16_000) + "needle" + new string('b', 32_768 - 16_006);
        var bounded = Write("bounded.txt", "needle" + new string('a', 32_768) + "\n" + lineAtLimit + "\nneedle");

        var hits = Search(Options("needle", contents: true));

        Assert.Collection(hits,
            hit =>
            {
                Assert.Equal(bounded, hit.Path);
                Assert.Equal(2, hit.Line);
                var snippet = Assert.IsType<string>(hit.Snippet);
                Assert.Equal(240, snippet.Length);
                Assert.Contains("needle", snippet);
                Assert.Equal(16_000, hit.MatchStart);
                Assert.Equal("needle", snippet.Substring(hit.MatchStart - hit.SnippetStart, hit.MatchLength));
            },
            hit => Assert.Equal(new SearchHit(bounded, false, 3, "needle") { MatchLength = 6 }, hit));
    }

    [Fact]
    public void LargeFileOptionSearchesBeyondTheDefaultSizeLimit()
    {
        var path = Write("long.log", new string('a', 4095) + "\nneedle\n");
        using (var stream = File.OpenWrite(path))
        {
            stream.Position = 4103;
            stream.Write(new byte[4096].Select(_ => (byte)' ').ToArray());
            stream.SetLength(16 * 1024 * 1024 + 1);
        }
        Assert.Equal(2, Assert.Single(Search(Options("needle", true) with { LargeFiles = true })).Line);
    }

    [Fact]
    public void RegexMatchesNamesAndLinesAndRejectsAnInvalidPattern()
    {
        var file = Write("nested/Code42.txt", "ignore\ncodes: Code42 Code43");

        Assert.Equal(file, Assert.Single(Search(Options(@"^code\d+\.txt$") with { Regex = true })).Path);
        Assert.Equal(new SearchHit(file, false, 2, "codes: Code42 Code43") { MatchStart = 7, MatchLength = 6 },
            Assert.Single(Search(Options(@"\bCode(\d+)\b", contents: true) with { Regex = true })));
        Assert.Throws<RegexParseException>(() => Search(Options("[") with { Regex = true }));
    }

    [Fact]
    public void RegexTimeoutStopsTheCurrentFileAndSearchContinues()
    {
        Write("slow.txt", new string('a', 16_384) + "!\nok");
        var fast = Write("fast.txt", "ok");
        var options = Options("(a+)+$|^ok$", contents: true) with { Regex = true };

        Assert.Equal(new SearchHit(fast, false, 1, "ok") { MatchLength = 2 }, Assert.Single(Search(options)));
    }

    [Fact]
    public void SearchStreamsHitsAndHonorsCancellationBetweenLines()
    {
        using var cancellation = new CancellationTokenSource();
        var results = SearchService.Run(Options("needle", contents: true), cancellation.Token);
        var file = Write("lines.txt", "needle\nneedle\n");
        using var hits = results.GetEnumerator();

        Assert.True(hits.MoveNext());
        Assert.Equal(new SearchHit(file, false, 1, "needle") { MatchLength = 6 }, hits.Current);
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => hits.MoveNext());
        Assert.Throws<OperationCanceledException>(() => results.ToArray());
    }

    [Fact]
    public void ParallelContentSearchKeepsEntryOrderAndCoverage()
    {
        for (int i = 0; i < 300; i++)
            Write($"{i:D3}.txt", (i % 50 == 0 ? new string('x', 1100 * 1024).Insert(1024, "\n") : "") + "\nneedle\nneedle\n");
        var coverage = new SearchCoverage();

        var hits = SearchService.Run(Options("needle", contents: true), default, coverage).ToArray();

        var entries = _root.EnumerateFiles().SelectMany(file => new[] { file.FullName, file.FullName });
        Assert.Equal(entries, hits.Select(hit => hit.Path));
        Assert.All(hits.Chunk(2), pair => Assert.True(pair[0].Line < pair[1].Line));
        Assert.Equal(300, coverage.OpenedFiles);
        Assert.Equal(6, coverage.LongLines);
    }

    [Fact]
    public void MissingRootAndEmptyQueryProduceNoHits()
    {
        Write("needle.txt", "needle");

        Assert.Empty(Search(Options("needle") with { Root = Path.Combine(_root.FullName, "missing") }));
        Assert.Empty(Search(Options("")));
    }

    [Fact]
    public void SearchContinuesWhenADirectoryDisappearsBeforeDescent()
    {
        Write("needle-folder/needle-child.txt", "");
        var sibling = Write("needle-sibling.txt", "");
        var folder = Path.Combine(_root.FullName, "needle-folder");
        var hits = new List<string>();

        foreach (var hit in SearchService.Run(Options("needle"), CancellationToken.None))
        {
            hits.Add(hit.Path);
            if (hit.Path == folder)
                Directory.Delete(folder, recursive: true);
        }

        Assert.Equal(new[] { folder, sibling }, hits.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void DirectoryAndFileSymlinksAreSkipped()
    {
        // Windows symlink creation may require a privilege unavailable to the test process.
        if (OperatingSystem.IsWindows())
            return;

        var target = Write("real/needle.txt", "needle");
        var alias = Path.Combine(_root.FullName, "needle-link");
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(target)!);
        Directory.CreateSymbolicLink(Path.Combine(_root.FullName, "real", "cycle"), _root.FullName);
        File.CreateSymbolicLink(Path.Combine(_root.FullName, "needle-alias.txt"), target);

        Assert.Equal(target, Assert.Single(Search(Options("needle"))).Path);
        Assert.Equal(target, Assert.Single(Search(Options("needle", contents: true))).Path);
        Assert.Empty(Search(Options("needle") with { Root = alias }));
        Assert.Empty(Search(Options("needle") with { Root = alias + Path.DirectorySeparatorChar }));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private SearchOptions Options(string query, bool contents = false) => new(_root.FullName, query, contents);

    private static SearchHit[] Search(SearchOptions options) => SearchService.Run(options, CancellationToken.None).ToArray();

    private string Write(string relativePath, string content)
    {
        var path = Path.GetFullPath(relativePath, _root.FullName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
