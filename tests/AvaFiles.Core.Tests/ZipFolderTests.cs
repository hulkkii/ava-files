using System.IO.Compression;
using System.Text;
using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class ZipFolderTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ava-zip-");
    private string ArchivePath => Path.Combine(root.FullName, "data!%21.zip");
    private ArchiveLocation Location => new(ArchivePath, "");

    [Fact]
    public void ListsImplicitFoldersAndSkipsUnsafeMembers()
    {
        Create(zip =>
        {
            Write(zip, "sub", "conflicts with a folder");
            Write(zip, "sub/Note.txt", "first");
            Write(zip, "sub/Note.txt", "duplicate");
            Write(zip, "sub/note.txt", "different file");
            zip.CreateEntry("empty/");
            zip.CreateEntry("hidden").ExternalAttributes = (int)FileAttributes.Hidden;
            Write(zip, "../escape.txt", "unsafe");
            Write(zip, "sub/../escape.txt", "unsafe");
            Write(zip, "/absolute.txt", "unsafe");
            Write(zip, "C:/absolute.txt", "unsafe");
            Write(zip, "sub\\escape.txt", "unsafe");
            zip.CreateEntry("symlink").ExternalAttributes = unchecked((int)0xA1FF0000);
        });

        using var archive = new ZipFolder(ArchivePath, default);
        Assert.Equal(Location, ArchiveLocation.Parse(Location.ToString()));
        Assert.Equal(Location.ToString(), (Location with { MemberPath = "sub" }).ParentAddress);
        Assert.Equal(new[] { "sub", "empty" }, archive.List("", false, default).Select(item => item.Location.Name));
        Assert.All(archive.List("", false, default), item => Assert.True(item.IsDirectory));
        Assert.Equal(new[] { "Note.txt", "note.txt" }, archive.List("sub", false, default).Select(item => item.Location.Name));
        Assert.Equal("first", Encoding.UTF8.GetString(archive.ReadArchivePrefix("sub/Note.txt", 100, default).Bytes));
        Assert.Single(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public void SearchesScopedContentsAndNamesWithExistingFilters()
    {
        Create(zip =>
        {
            Write(zip, "sub/Note.txt", "first\r\nThe renewal deadline\nrenewal again", Encoding.Unicode);
            Write(zip, "sub/other.log", "renewal");
            zip.CreateEntry("sub/.hidden/").ExternalAttributes = (int)(FileAttributes.Directory | FileAttributes.Hidden);
            Write(zip, "sub/.hidden/Note.txt", "renewal");
            Write(zip, "outside/Note.txt", "renewal");
        });

        var scope = (Location with { MemberPath = "sub" }).ToString();
        var options = new SearchOptions(scope, "RENEWAL .+", Contents: true, Regex: true, Glob: "*.TXT");
        var hits = SearchService.RunArchive(options, default, new()).ToArray();
        Assert.Equal(new int?[] { 2, 3 }, hits.Select(result => result.Hit.Line));
        Assert.All(hits, result => Assert.Equal("sub/Note.txt", result.Item.Location.MemberPath));
        Assert.Equal("The renewal deadline", hits[0].Hit.Snippet);
        Assert.Empty(SearchService.RunArchive(options with { MatchCase = true }, default, new()));
        Assert.Equal(3, SearchService.RunArchive(options with { Query = "renewal", IncludeHidden = true }, default, new()).Count());

        var nameHit = Assert.Single(SearchService.RunArchive(new SearchOptions(Location.ToString(), "sub", false), default, new()));
        Assert.True(nameHit.Hit.IsDirectory);
        Assert.Equal("sub", nameHit.Item.Location.MemberPath);
    }

    [Fact]
    public void ReadsOnlyTheRequestedPreviewPrefixAndHonorsLargeFileFilter()
    {
        Create(zip =>
        {
            using var stream = zip.CreateEntry("big.txt").Open();
            using var writer = new StreamWriter(stream);
            writer.WriteLine("needle");
            var line = new string('a', 4096);
            for (int i = 0; i < 4096; i++) writer.WriteLine(line);
        });

        using (var archive = new ZipFolder(ArchivePath, default))
        {
            var (bytes, truncated) = archive.ReadArchivePrefix("big.txt", 6, default);
            Assert.True(truncated);
            Assert.Equal("needle", Encoding.UTF8.GetString(bytes));
        }

        var options = new SearchOptions(Location.ToString(), "needle", true);
        var coverage = new SearchCoverage();
        Assert.Empty(SearchService.RunArchive(options, default, coverage));
        Assert.Equal(1, coverage.LargeFilesSkipped);
        Assert.Equal(1, Assert.Single(SearchService.RunArchive(options with { LargeFiles = true }, default, new())).Hit.Line);
    }

    [Fact]
    public void BoundsCentralDirectoryReadsAndReleasesCorruptArchives()
    {
        Create(zip =>
        {
            var prefix = new string('a', 4000);
            for (int i = 0; i < 2200; i++) zip.CreateEntry(prefix + i);
        });
        Assert.Throws<InvalidDataException>(() => new ZipFolder(ArchivePath, default));
        File.Delete(ArchivePath);
        File.WriteAllText(ArchivePath, "This file is not a ZIP archive.");
        Assert.Throws<InvalidDataException>(() => new ZipFolder(ArchivePath, default));
        File.Delete(ArchivePath);
    }

    [Fact]
    public void ArchiveSearchHonorsCancellation()
    {
        Create(zip => Write(zip, "a.txt", "needle\nneedle"));
        using var cancellation = new CancellationTokenSource();
        var options = new SearchOptions(Location.ToString(), "needle", true);
        using var hits = SearchService.RunArchive(options, cancellation.Token, new()).GetEnumerator();
        Assert.True(hits.MoveNext());
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => hits.MoveNext());
    }

    private void Create(Action<ZipArchive> write)
    {
        using var archive = ZipFile.Open(ArchivePath, ZipArchiveMode.Create);
        write(archive);
    }

    private static void Write(ZipArchive zip, string name, string text, Encoding? encoding = null)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), encoding ?? new UTF8Encoding(false));
        writer.Write(text);
    }

    public void Dispose() => root.Delete(true);
}
