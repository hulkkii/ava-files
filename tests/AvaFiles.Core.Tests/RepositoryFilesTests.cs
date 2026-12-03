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
            var coverage = new SearchCoverage();
            Assert.Equal(new[] { "good.cs", "keep.tmp" }, SearchService.Run(options, default, coverage).Select(h => Path.GetFileName(h.Path)).Order());
            // The ignored bin folder counts once, and test.tmp once. keep.tmp is un-ignored by the nested rule.
            Assert.Equal(2, coverage.IgnoredEntries);
            Assert.Equal(new[] { "bin", "test.tmp" }, coverage.IgnoredExamples.Select(Path.GetFileName).Order());
            var noRules = new SearchCoverage();
            _ = SearchService.Run(options with { IncludeIgnored = true }, default, noRules).ToList();
            Assert.Equal(0, noRules.IgnoredEntries);
            Assert.Equal(4, SearchService.Run(options with { IncludeIgnored = true }, default).Count());
            var nested = src.CreateSubdirectory("nested");
            using var innerGit = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = nested.FullName })!;
            innerGit.WaitForExit();
            File.WriteAllText(Path.Combine(nested.FullName, ".gitignore"), "private.txt");
            File.WriteAllText(Path.Combine(nested.FullName, "private.txt"), "needle");
            Assert.Equal(2, SearchService.Run(options, default).Count());
            string[] indexed = ["bin/test.cs", "test.tmp", "keep.tmp", "good.cs", "nested/private.txt"];
            var candidates = indexed.Select(name => Path.Combine(src.FullName, name));
            var indexCoverage = new SearchCoverage();
            Assert.Equal(new[] { "good.cs", "keep.tmp" },
                IndexedFiles.InScope(candidates, options, default, indexCoverage).Select(file => file.Name).Order());
            // bin, test.tmp and the nested repository's private.txt.
            Assert.Equal(3, indexCoverage.IgnoredEntries);
            Assert.Equal(indexed.Length, IndexedFiles.InScope(candidates, options with { IncludeIgnored = true }, default).Count());
            // Searching inside an ignored folder, such as build output the user opened, searches all of it.
            string bin = Path.Combine(src.FullName, "bin");
            File.WriteAllText(Path.Combine(bin, "skip.tmp"), "needle");
            var insideIgnored = options with { Root = bin };
            Assert.Equal(new[] { "skip.tmp", "test.cs" }, SearchService.Run(insideIgnored, default).Select(h => Path.GetFileName(h.Path)).Order());
            Assert.Equal(new[] { "skip.tmp", "test.cs" },
                IndexedFiles.InScope(new[] { "test.cs", "skip.tmp" }.Select(name => Path.Combine(bin, name)), insideIgnored, default).Select(file => file.Name).Order());
        }
        finally { repo.Delete(true); }
    }

    [Fact]
    public void SearchSkipsANestedRepositoryGitCannotReadAndKeepsSearching()
    {
        var root = Directory.CreateTempSubdirectory("ava-skip-");
        try
        {
            var good = root.CreateSubdirectory("good");
            var blocked = root.CreateSubdirectory("blocked");
            // A .git file that points nowhere makes Git refuse the repository, like a repository another account owns.
            File.WriteAllText(Path.Combine(blocked.FullName, ".git"), "gitdir: missing\n");
            File.WriteAllText(Path.Combine(good.FullName, "a.txt"), "needle");
            File.WriteAllText(Path.Combine(blocked.FullName, "b.txt"), "needle");
            var options = new SearchOptions(root.FullName, "needle", true);
            var coverage = new SearchCoverage();
            Assert.Equal(new[] { "a.txt" }, SearchService.Run(options, default, coverage).Select(hit => Path.GetFileName(hit.Path)));
            var skipped = Assert.Single(coverage.SkippedRepositories);
            Assert.Equal(blocked.FullName, skipped.Path);
            Assert.Contains("“blocked”", skipped.Reason);

            var unfiltered = options with { UnfilteredRepositories = new HashSet<string> { blocked.FullName } };
            var retry = new SearchCoverage();
            Assert.Equal(new[] { "a.txt", "b.txt" }, SearchService.Run(unfiltered, default, retry).Select(hit => Path.GetFileName(hit.Path)).Order());
            Assert.Empty(retry.SkippedRepositories);

            string[] candidates = [Path.Combine(good.FullName, "a.txt"), Path.Combine(blocked.FullName, "b.txt")];
            var indexed = new SearchCoverage();
            Assert.Equal(new[] { "a.txt" }, IndexedFiles.InScope(candidates, options, default, indexed).Select(file => file.Name));
            Assert.Single(indexed.SkippedRepositories);
            Assert.Equal(2, IndexedFiles.InScope(candidates, unfiltered, default).Count());
        }
        finally { root.Delete(true); }
    }
}
