using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class GitDiffTests
{
    [Fact]
    public async Task DiffSeparatesIndexAndWorktreeWithoutRunningConfiguredPrograms()
    {
        var repo = Directory.CreateTempSubdirectory("ava-diff-");
        try
        {
            string path = Path.Combine(repo.FullName, "code[1].txt");
            string attributes = Path.Combine(repo.FullName, ".gitattributes");
            await Git("init", "-q");
            File.WriteAllText(path, "baseline\n");
            File.WriteAllText(attributes, "*.txt diff=sample filter=sample\n");
            await Git("add", "--", "code[1].txt", ".gitattributes");
            await Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "Base");
            File.WriteAllText(path, "staged edit\n");
            await Git("add", "--", "code[1].txt");
            File.WriteAllText(path, "working edit\n");
            await Git("config", "diff.sample.command", "git rev-parse --verify HEAD");
            await Git("config", "diff.sample.textconv", "git rev-parse --verify HEAD");
            await Git("config", "filter.sample.clean", "git rev-parse --verify HEAD");
            await Git("config", "filter.sample.required", "true");

            var change = (await GitWorkspace.ReadAsync(repo.FullName, default))!.ChangeAt(path)!;
            string staged = await GitDiff.ReadAsync(repo.FullName, change, GitDiffKind.Staged, default);
            Assert.Contains("-baseline", staged);
            Assert.Contains("+staged edit", staged);
            Assert.DoesNotContain("working edit", staged);
            string unstaged = await GitDiff.ReadAsync(repo.FullName, change, GitDiffKind.Unstaged, default);
            Assert.Contains("-staged edit", unstaged);
            Assert.Contains("+working edit", unstaged);
        }
        finally { DeleteRepository(repo); }

        Task<string> Git(params string[] args) => GitWorkspace.RunAsync(repo.FullName, args, default);
    }

    [Fact]
    public async Task DiffReadsUntrackedFilesAndDeletionsAndBoundsOutput()
    {
        var repo = Directory.CreateTempSubdirectory("ava-diff-");
        try
        {
            await Git("init", "-q");
            string tracked = Path.Combine(repo.FullName, "deleted.txt");
            File.WriteAllText(tracked, "removed line\n");
            await Git("add", "--", "deleted.txt");
            await Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "Base");
            File.Delete(tracked);
            var deletion = new GitChange(tracked, ' ', 'D');
            Assert.Contains("-removed line", await GitDiff.ReadAsync(repo.FullName, deletion, GitDiffKind.Unstaged, default));
            await Git("add", "-u");
            Assert.Contains("-removed line",
                await GitDiff.ReadAsync(repo.FullName, deletion with { Index = 'D', WorkTree = ' ' }, GitDiffKind.Staged, default));

            string path = Path.Combine(repo.FullName, "-");
            File.WriteAllText(path, "new line\n");
            var untracked = new GitChange(path, '?', '?');
            Assert.Contains("+new line", await GitDiff.ReadAsync(repo.FullName, untracked, GitDiffKind.Unstaged, default));
            File.WriteAllBytes(path, [0, 1, 2]);
            Assert.Contains("Binary files", await GitDiff.ReadAsync(repo.FullName, untracked, GitDiffKind.Unstaged, default));
            File.WriteAllText(path, new string('x', 300 * 1024));
            await Assert.ThrowsAsync<IOException>(() => GitDiff.ReadAsync(repo.FullName, untracked, GitDiffKind.Unstaged, default));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                GitDiff.ReadAsync(repo.FullName, untracked, GitDiffKind.Unstaged, new CancellationToken(canceled: true)));
        }
        finally { DeleteRepository(repo); }

        Task<string> Git(params string[] args) => GitWorkspace.RunAsync(repo.FullName, args, default);
    }

    static void DeleteRepository(DirectoryInfo repo)
    {
        if (OperatingSystem.IsWindows())
            foreach (string path in Directory.EnumerateFiles(repo.FullName, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
        repo.Delete(true);
    }
}
