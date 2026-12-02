using Xunit;

namespace AvaFiles.Core.Tests;

public sealed class GitWorkspaceTests
{
    [Fact]
    public async Task ReadsBranchChangedPathsAndLinkedWorktrees()
    {
        var temp = Directory.CreateTempSubdirectory("ava-git-status-");
        try
        {
            string root = temp.CreateSubdirectory("repo").FullName;
            string src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
            Task<string> Git(params string[] args) => GitWorkspace.RunAsync(root, args, default);
            await Git("init", "-q", "-b", "feature");
            File.WriteAllText(Path.Combine(root, ".gitignore"), "*.ignore\n");
            string old = Path.Combine(src, "old name");
            File.WriteAllText(old, "rename me");
            string mixed = Path.Combine(src, "work.txt");
            File.WriteAllText(mixed, "original");
            string removed = Path.Combine(root, "removed");
            File.WriteAllText(removed, "was here");
            File.WriteAllText(Path.Combine(root, "replacement"), "was tracked");
            await Git("add", ".");
            await Git("-c", "user.name=Test", "-c", "user.email=t@example.invalid", "commit", "-qm", "base");
            string linked = Path.Combine(temp.FullName, "linked tree");
            await Git("worktree", "add", "-q", "--detach", linked);
            await Git("mv", "src/old name", "src/new name");
            await Git("rm", "--cached", "replacement");
            File.WriteAllText(mixed, "stage this");
            await Git("add", "src/work.txt");
            File.WriteAllText(mixed, "working tree edits");
            File.Delete(removed);
            File.WriteAllText(Path.Combine(src, "new file"), "new");
            File.WriteAllText(Path.Combine(src, "private.ignore"), "ignored");
            var workspace = Assert.IsType<GitWorkspace>(await GitWorkspace.ReadAsync(src, default));
            Assert.Equal(root, workspace.Root);
            Assert.Equal("feature", workspace.Branch);
            Assert.Equal(5, workspace.Changes.Count);
            Assert.Equal("MM", workspace.ChangeAt(mixed)?.Code);
            Assert.Equal('D', workspace.ChangeAt(removed)?.WorkTree);
            Assert.Equal(old, workspace.ChangeAt(Path.Combine(src, "new name"))?.OriginalPath);
            Assert.Equal("D?", workspace.ChangeAt(Path.Combine(root, "replacement"))?.Code);
            Assert.True(workspace.HasChangedChildren(src));
            Assert.Equal("??", workspace.ChangeAt(Path.Combine(src, "new file"))?.Code);
            Assert.Null(workspace.ChangeAt(Path.Combine(src, "private.ignore")));
            Assert.Contains(linked, await GitWorkspace.WorktreesAsync(root, default));
            Assert.Equal([linked], await GitWorkspace.WorktreesAsync(src, default, excludeCurrent: true));
            if (!OperatingSystem.IsWindows())
            {
                string alias = Path.Combine(temp.FullName, "alias");
                Directory.CreateSymbolicLink(alias, root);
                try { Assert.Equal([linked], await GitWorkspace.WorktreesAsync(alias, default, excludeCurrent: true)); }
                finally { Directory.Delete(alias); }
            }
            Assert.StartsWith("HEAD @ ", (await GitWorkspace.ReadAsync(linked, default))!.Branch);
            Assert.Null(await GitWorkspace.ReadAsync(temp.FullName, default));
        }
        finally
        {
            // On Windows Git object files can be read-only.
            foreach (string file in Directory.EnumerateFiles(temp.FullName, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            temp.Delete(true);
        }
    }
}
