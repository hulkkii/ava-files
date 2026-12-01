using System.Diagnostics;
using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class RepositoryFilesTests
{
    [Fact]
    public void SearchUsesNestedIgnoreRulesFromInsideARepository()
    {
        var repo = Directory.CreateTempSubdirectory("ava-repo-");
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = repo.FullName })!;
            git.WaitForExit();
            Assert.Equal(0, git.ExitCode);
            var src = repo.CreateSubdirectory("src");
            src.CreateSubdirectory("bin");
            File.WriteAllText(Path.Combine(repo.FullName, ".gitignore"), "bin/\n*.tmp\n");
            File.WriteAllText(Path.Combine(src.FullName, ".gitignore"), "!keep.tmp\n");
            foreach (var name in new[] { "bin/test.cs", "test.tmp", "keep.tmp", "good.cs" })
                File.WriteAllText(Path.Combine(src.FullName, name), "needle");
            Assert.Equal(repo.FullName, RepositoryFiles.FindRoot(src.FullName));
            var options = new SearchOptions(src.FullName, "needle", true);
            Assert.Equal(new[] { "good.cs", "keep.tmp" }, SearchService.Run(options, default).Select(h => Path.GetFileName(h.Path)).Order());
            Assert.Equal(4, SearchService.Run(options with { IncludeIgnored = true }, default).Count());
            var nested = src.CreateSubdirectory("nested");
            using var innerGit = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = nested.FullName })!;
            innerGit.WaitForExit();
            File.WriteAllText(Path.Combine(nested.FullName, ".gitignore"), "private.txt");
            File.WriteAllText(Path.Combine(nested.FullName, "private.txt"), "needle");
            Assert.Equal(2, SearchService.Run(options, default).Count());
            string[] indexed = ["bin/test.cs", "test.tmp", "keep.tmp", "good.cs", "nested/private.txt"];
            var candidates = indexed.Select(name => Path.Combine(src.FullName, name));
            Assert.Equal(new[] { "good.cs", "keep.tmp" },
                IndexedFiles.InScope(candidates, options, default).Select(file => file.Name).Order());
            Assert.Equal(indexed.Length, IndexedFiles.InScope(candidates, options with { IncludeIgnored = true }, default).Count());
            var insideIgnored = options with { Root = Path.Combine(src.FullName, "bin") };
            Assert.Empty(SearchService.Run(insideIgnored, default));
        }
        finally { repo.Delete(true); }
    }
}
