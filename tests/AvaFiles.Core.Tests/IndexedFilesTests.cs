using Xunit;

namespace AvaFiles.Core.Tests;

public class IndexedFilesTests
{
    [Fact]
    public void CandidatesAreScopedFilteredDeduplicatedAndNeverExpandedByAFolderWalk()
    {
        var temp = Directory.CreateTempSubdirectory("ava-index-paths-");
        try
        {
            var root = temp.CreateSubdirectory("search").FullName;
            string Create(string path)
            {
                path = Path.GetFullPath(path, root);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "match");
                return path;
            }
            var a = Create("nested/a.cs");
            Create("nested/unindexed.cs");
            var hidden = Create(OperatingSystem.IsWindows() ? "excluded/b.cs" : ".excluded/b.cs");
            if (OperatingSystem.IsWindows()) File.SetAttributes(Path.GetDirectoryName(hidden)!, FileAttributes.Hidden);
            var other = Create("../outside.cs");
            var wrongType = Create("nested/file.log");
            string[] reply = [a, a, other, hidden, wrongType, Path.Combine(root, "vanished.cs")];
            var options = new SearchOptions(root, "match", true, Glob: "*.cs");
            Assert.Equal(new[]{a}, IndexedFiles.InScope(reply, options, default).Select(file => file.FullName));
            Assert.Equal(2, IndexedFiles.InScope(reply, options with { IncludeHidden = true }, default).Count());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void FoldersAreScopedVisibleAndNamedByTheReply()
    {
        var temp = Directory.CreateTempSubdirectory("ava-index-folders-");
        try
        {
            var root = temp.CreateSubdirectory("search");
            var plans = root.CreateSubdirectory("nested").CreateSubdirectory("plans").FullName;
            var hiddenParent = root.CreateSubdirectory(OperatingSystem.IsWindows() ? "cache" : ".cache");
            if (OperatingSystem.IsWindows()) hiddenParent.Attributes |= FileAttributes.Hidden;
            var hiddenChild = hiddenParent.CreateSubdirectory("plans").FullName;
            var outside = temp.CreateSubdirectory("plans").FullName;
            string[] reply = [plans, plans + Path.DirectorySeparatorChar, hiddenChild, outside, root.FullName, Path.Combine(root.FullName, "vanished")];
            var options = new SearchOptions(root.FullName, "plans", true, AlsoNames: true);
            Assert.Equal(new[] { plans }, IndexedFiles.FoldersInScope(reply, options, default).Select(folder => folder.FullName));
            Assert.Equal(2, IndexedFiles.FoldersInScope(reply, options with { IncludeHidden = true }, default).Count());
            var hits = SearchService.RunNames(options, IndexedFiles.FoldersInScope(reply, options, default), default, new()).ToArray();
            Assert.True(hits is [{ IsDirectory: true, IsNameMatch: true }] && hits[0].Path == plans);
        }
        finally { temp.Delete(true); }
    }
}
