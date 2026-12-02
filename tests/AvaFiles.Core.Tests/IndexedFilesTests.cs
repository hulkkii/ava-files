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
            var hidden = Create(".excluded/b.cs");
            var other = Create("../outside.cs");
            var wrongType = Create("nested/file.log");
            string[] reply = [a, a, other, hidden, wrongType, Path.Combine(root, "vanished.cs")];
            var options = new SearchOptions(root, "match", true, Glob: "*.cs");
            Assert.Equal(new[]{a}, IndexedFiles.InScope(reply, options, default).Select(file => file.FullName));
            Assert.Equal(2, IndexedFiles.InScope(reply, options with { IncludeHidden = true }, default).Count());
        }
        finally { temp.Delete(true); }
    }
}
