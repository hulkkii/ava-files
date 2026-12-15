using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

internal sealed record RiverCodeDraft(string Text, string? Repository)
{
    internal Uri Link(CodeAssistant app) => new(app.Scheme + "://new?prompt=" + Uri.EscapeDataString(Text) +
        (Repository == null ? "" : "&repo=" + Uri.EscapeDataString(Repository)));

    internal static async Task<RiverCodeDraft> Create(Entry entry)
    {
        ArchiveLocation? archive = entry.IsArchiveMember ? ArchiveLocation.Parse(entry.FullPath) : null;
        string path = archive?.ArchivePath ?? entry.FullPath;
        string folder = entry.Folder && archive == null ? path : Path.GetDirectoryName(path)!;
        string? root = RepositoryFiles.FindRoot(folder);
        string? repo = null;
        if (root != null)
        {
            var remotes = await Output("git", root, "config", "--null", "--get-regexp", @"^remote\..*\.url$");
            if (remotes != null)
            {
                foreach (string config in remotes.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                             .OrderByDescending(line => line.StartsWith("remote.origin.url\n", StringComparison.Ordinal)))
                {
                    int split = config.IndexOf('\n');
                    if (split >= 0 && GitHubRepository(config[(split + 1)..]) is { } github) { repo = github; break; }
                }
            }
        }
        string reference = repo == null ? path : Path.GetRelativePath(root!, path).Replace(Path.DirectorySeparatorChar, '/');
        if (archive is { } zip) reference += "!/" + zip.MemberPath;
        string subject = entry.Folder ? "folder" : "file";
        string text = entry.Line is int lineNumber
            ? $"Explain the code or text at line {lineNumber} in {reference}."
            : $"Explain the {subject} {reference}.";
        return new(text, repo);
    }

    internal static string? GitHubRepository(string remote)
    {
        const string scp = "git@github.com:";
        string path;
        if (remote.StartsWith(scp, StringComparison.OrdinalIgnoreCase)) path = remote[scp.Length..];
        else if (Uri.TryCreate(remote, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh" or "git" &&
                 uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            path = uri.AbsolutePath.TrimStart('/');
        else return null;
        path = path.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        return Regex.IsMatch(path, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/(?!\.+\z)[A-Za-z0-9._-]{1,100}\z") ? path : null;
    }

    // Windows and macOS resolve the protocol as part of the native launch. On Linux,
    // a successful opener invocation can precede a missing-handler error.
    internal static async Task<bool> Open(Uri link, Func<Uri, Task<bool>> launch)
    {
        if (OperatingSystem.IsLinux() &&
            await Output("xdg-mime", null, "query", "default", "x-scheme-handler/" + link.Scheme) is { } handler &&
            string.IsNullOrWhiteSpace(handler)) return false;
        return await launch(link);
    }

    internal static async Task<string?> Output(string command, string? folder, params string[] arguments)
    {
        var info = new ProcessStartInfo(command) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        if (folder != null) info.WorkingDirectory = folder;
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); return null; }
            await stderr;
            return process.ExitCode == 0 ? await stdout : null;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException) { return null; }
    }
}
