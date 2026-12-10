using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AvaFiles.Core;

public sealed class GitIgnoreRulesException(string message, Exception innerException) : IOException(message, innerException);

public static class RepositoryFiles
{
    internal static bool IsRoot(string folder)
    {
        string marker = Path.Combine(folder, ".git");
        return File.Exists(Path.Combine(marker, "HEAD")) || File.Exists(marker);
    }

    public static string? FindRoot(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            if (IsRoot(dir.FullName)) return dir.FullName;
        }
        return null;
    }

    /// <summary>
    /// The ignore rules for a search root, or null when it is outside Git or ignored files are included. A root that is
    /// itself ignored, such as build output the user opened, gets no rules: searching it means searching all of it.
    /// </summary>
    internal static HashSet<string>? RootRules(string root, bool includeIgnored, IReadOnlySet<string>? unfiltered, CancellationToken token)
    {
        if (includeIgnored || FindRoot(root) is { } repo && unfiltered?.Contains(repo) == true) return null;
        var rules = Ignored(root, token);
        return rules?.Contains(root) == true ? null : rules;
    }

    // Ask Git for the excluded paths, including nested ignore files and negations.
    // --directory lets the scanner prune a whole ignored subtree in one lookup.
    internal static HashSet<string>? Ignored(string folder, CancellationToken token)
    {
        if (FindRoot(folder) is not { } root) return null;
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-c", "core.fsmonitor=false", "ls-files", "-z", "--others", "--ignored", "--exclude-standard", "--directory", "--", "." })
            start.ArgumentList.Add(arg);
        using var git = new Process { StartInfo = start };
        try { git.Start(); }
        catch (Win32Exception ex) { throw new GitIgnoreRulesException("Git is unavailable.", ex); }
        using var cancel = token.Register(() =>
        {
            // Git for Windows' git.exe on PATH is a launcher. Killing only it would leave the real git holding the
            // output pipe, so the read below would wait for the whole listing.
            try { if (!git.HasExited) git.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });
        var error = git.StandardError.ReadToEndAsync();
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        token.ThrowIfCancellationRequested();
        if (git.ExitCode != 0)
        {
            string details = error.GetAwaiter().GetResult().Trim();
            string message = OwnershipError(details, root) ?? $"Git could not read ignore rules for “{Path.GetFileName(root)}”.";
            throw new GitIgnoreRulesException(message, new GitCommandException(details, git.ExitCode));
        }
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => Path.GetFullPath(name.TrimEnd('/'), folder))
            .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <summary>
    /// Reads a nested repository's ignore rules. Returns false and records the repository when Git refuses, so the
    /// caller can skip it and keep searching. A repository in <paramref name="unfiltered"/> gets no rules.
    /// </summary>
    internal static bool TryNestedRules(string repository, IReadOnlySet<string>? unfiltered, CancellationToken token,
        SearchCoverage? coverage, out HashSet<string>? rules)
    {
        rules = null;
        if (unfiltered?.Contains(repository) == true) return true;
        try
        {
            rules = Ignored(repository, token);
            return true;
        }
        catch (GitIgnoreRulesException ex)
        {
            coverage?.Skip(repository, ex.Message);
            return false;
        }
    }

    internal static string? OwnershipError(string error, string folder) =>
        error.Contains("detected dubious ownership", StringComparison.Ordinal) ||
        error.Contains("git config --global --add safe.directory", StringComparison.Ordinal)
            ? $"Git blocked access to “{Path.GetFileName(FindRoot(folder) ?? folder)}” because another account owns the repository."
            : null;
}
