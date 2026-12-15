using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AvaFiles.Desktop;

/// <summary>How a River Code thread is shown: waiting for the user, working, done, or stopped.</summary>
internal enum RiverThreadState { Waiting, Active, Completed, Stopped, Idle, Other }

internal sealed record RiverThread(string Id, string Title, string Status, string? Link, DateTimeOffset Updated, string? Model)
{
    internal RiverThreadState State => Status switch
    {
        "waiting" => RiverThreadState.Waiting,
        "preparing" or "queued" or "starting" or "running" => RiverThreadState.Active,
        "completed" => RiverThreadState.Completed,
        "failed" or "interrupted" or "cancelled" or "rolled_back" => RiverThreadState.Stopped,
        "idle" => RiverThreadState.Idle,
        _ => RiverThreadState.Other,
    };

    internal bool IsLive => State is RiverThreadState.Waiting or RiverThreadState.Active;

    /// <summary>Words for the status bar: what the thread is doing, or how long ago it stopped.</summary>
    internal string Describe(DateTimeOffset now) => State switch
    {
        RiverThreadState.Waiting => "needs input",
        RiverThreadState.Active => Status,
        _ => $"{(State == RiverThreadState.Stopped || State == RiverThreadState.Other ? Status.Replace('_', ' ') : "done")} · {Ago(now - Updated)}",
    };

    static string Ago(TimeSpan age) => age.TotalMinutes < 1 ? "just now"
        : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
        : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago" : $"{(int)age.TotalDays} d ago";
}

internal enum RiverListOutcome { Threads, NoProject, Unavailable }

/// <param name="ProjectId">The River Code project the threads belong to, when the reply names one.</param>
internal sealed record RiverThreadList(RiverListOutcome Outcome, IReadOnlyList<RiverThread> Threads, string? ProjectId = null)
{
    internal static readonly RiverThreadList NoProject = new(RiverListOutcome.NoProject, []);
    internal static readonly RiverThreadList Unavailable = new(RiverListOutcome.Unavailable, []);

    /// <summary>How long a finished thread stays in the status bar.</summary>
    internal static readonly TimeSpan Recent = TimeSpan.FromHours(24);

    /// <summary>
    /// The threads worth a glance: waiting ones first, then working ones, then those that stopped in the last day,
    /// newest first. Settled, snoozed and archived threads were left out when the list was read.
    /// </summary>
    internal IReadOnlyList<RiverThread> Relevant(DateTimeOffset now) => Threads
        .Where(thread => thread.IsLive || (thread.State != RiverThreadState.Idle && now - thread.Updated <= Recent))
        .OrderBy(thread => thread.State switch { RiverThreadState.Waiting => 0, RiverThreadState.Active => 1, _ => 2 })
        .ThenByDescending(thread => thread.Updated)
        .ToArray();

    /// <summary>
    /// Reads <c>t3 thread list --json</c>. Settled, snoozed and archived threads are skipped, and so are subagents, which
    /// the CLI already drops. A fork is a thread of its own and stays.
    /// </summary>
    internal static RiverThreadList Parse(string json, CodeAssistant app)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return Unavailable;
        var threads = new List<RiverThread>();
        string? projectId = null;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object) projectId ??= Text(item, "projectId");
            if (item.ValueKind != JsonValueKind.Object || Flag(item, "settled") || Flag(item, "snoozed") || Flag(item, "archived") ||
                Text(item, "relationshipToParent") == "subagent") continue;
            if (Text(item, "threadId") is not { } id || !DateTimeOffset.TryParse(Text(item, "updatedAt"), out var updated)) continue;
            string status = Text(item, "status") ?? "unknown";
            if (item.TryGetProperty("waitingForInput", out var waiting))
            {
                if (waiting.ValueKind == JsonValueKind.True) status = "waiting";
                else if (waiting.ValueKind == JsonValueKind.False && status == "waiting") status = "running";
            }
            threads.Add(new(id, Text(item, "title") is { Length: > 0 } title ? title : "Untitled thread", status,
                ThreadLink(Text(item, "link"), app, id),
                updated, Text(item, "model")));
        }
        return new(RiverListOutcome.Threads, threads, projectId);
    }

    static string? ThreadLink(string? link, CodeAssistant app, string id)
    {
        if (link == null) return null;
        const string hosted = "https://app.t3.codes/threads/";
        string prefix = app.Scheme + "://threads/";
        string? path = link.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? link[prefix.Length..] :
            app == CodeAssistant.T3 && link.StartsWith(hosted, StringComparison.OrdinalIgnoreCase) ? link[hosted.Length..] : null;
        if (path == null || path.IndexOfAny(['?', '#', '\\']) >= 0 || path.Split('/') is not [var environment, var thread] ||
            environment is "" or "." or ".." || Uri.UnescapeDataString(thread) != id) return null;
        return prefix + path;
    }

    static bool Flag(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

internal interface IRiverCodeThreads
{
    /// <summary>
    /// Lists the threads of project <paramref name="projectId"/>, or, without one, of the River Code project that
    /// contains <paramref name="folder"/>.
    /// </summary>
    Task<RiverThreadList> List(string folder, string? projectId, CancellationToken token);

    /// <summary>The thread's latest message, or null when it can't be read.</summary>
    Task<string?> LastMessage(string threadId, CancellationToken token);
}

/// <summary>
/// Asks the selected app's <c>t3</c> command, which the desktop app installs in <c>&lt;T3CODE_HOME&gt;/bin</c>. The folder goes
/// in as the working folder, never as an argument, because <c>t3.cmd</c> passes its arguments through cmd.exe.
/// </summary>
internal sealed partial class RiverCodeCli(string command, CodeAssistant app, string home) : IRiverCodeThreads
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    internal string Command => command;

    internal static RiverCodeCli? Find(CodeAssistant app)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string defaultHome = Path.Combine(profile, app.Home);
        string[] names = OperatingSystem.IsWindows() ? ["t3.cmd", "t3.exe"] : ["t3"];
        string? In(string folder, string[] commands) =>
            commands.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

        if (Environment.GetEnvironmentVariable("T3CODE_HOME") is { Length: > 0 } custom && Path.IsPathFullyQualified(custom) &&
            In(Path.Combine(custom, "bin"), names) is { } shim && LauncherApp(shim) == app)
            return new(shim, app, custom);
        if (In(Path.Combine(defaultHome, "bin"), names) is { } installed) return new(installed, app, defaultHome);

        string[] riverNames = OperatingSystem.IsWindows() ? ["rivercode.cmd", "rivercode.exe"] : ["rivercode"];
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (string folder in folders.Append(Path.Combine(profile, ".local", "bin")))
        {
            if (!Path.IsPathFullyQualified(folder)) continue;
            if (app == CodeAssistant.River && In(folder, riverNames) is { } river) return new(river, app, defaultHome);
            if (In(folder, names) is { } candidate && LauncherApp(candidate) == app) return new(candidate, app, defaultHome);
        }
        return null;
    }

    // Both desktop apps install a launcher called t3. A custom installation can have either app's name inside it.
    static CodeAssistant LauncherApp(string path)
    {
        if (path.Contains(".river-code" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return CodeAssistant.River;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var reader = File.OpenText(path);
                var buffer = new char[2048];
                var header = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
                if (header.Contains("River Code", StringComparison.OrdinalIgnoreCase) || header.Contains("rivercode", StringComparison.OrdinalIgnoreCase) ||
                    header.Contains(".river-code", StringComparison.OrdinalIgnoreCase))
                    return CodeAssistant.River;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return CodeAssistant.T3;
    }

    public async Task<RiverThreadList> List(string folder, string? projectId, CancellationToken token)
    {
        // An id passes the id pattern, so cmd.exe has nothing to parse in it. A folder only ever goes in as the working folder.
        bool byId = projectId != null && IdPattern().IsMatch(projectId);
        var (exit, output, error) = byId
            ? await Run(null, token, "thread", "list", "--project", projectId!, "--json").ConfigureAwait(false)
            : await Run(folder, token, "thread", "list", "--json").ConfigureAwait(false);
        if (exit == 0 && output != null)
        {
            try { return RiverThreadList.Parse(output, app); }
            catch (JsonException) { return RiverThreadList.Unavailable; }
        }
        return (output + error).Contains($"No {app.Name} project", StringComparison.Ordinal) ? RiverThreadList.NoProject : RiverThreadList.Unavailable;
    }

    public async Task<string?> LastMessage(string threadId, CancellationToken token)
    {
        if (!IdPattern().IsMatch(threadId)) return null;
        var (exit, output, _) = await Run(null, token, "thread", "show", threadId, "--messages", "1", "--json").ConfigureAwait(false);
        if (exit != 0 || output == null) return null;
        try
        {
            using var document = JsonDocument.Parse(output);
            if (!document.RootElement.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array) return null;
            var last = messages.EnumerateArray().LastOrDefault();
            return last.ValueKind == JsonValueKind.Object && last.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    // T3's initial thread has the form thread:project:<project UUID>:<thread UUID>.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_:-]{0,127}\z")]
    private static partial Regex IdPattern();

    async Task<(int Exit, string? Output, string Error)> Run(string? folder, CancellationToken token, params string[] arguments)
    {
        var info = new ProcessStartInfo(command)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder ?? Path.GetTempPath(),
        };
        info.Environment["T3CODE_HOME"] = home;
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info)!;
            // A background check yields the processor to whatever the user is doing.
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Timeout);
            // The deadline covers the reads too: a child that keeps a pipe open must not hold the caller.
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                await Task.WhenAll(output, error).WaitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                // The abandoned reads fail once the process is disposed; observe them.
                _ = output.ContinueWith(read => read.Exception, TaskScheduler.Default);
                _ = error.ContinueWith(read => read.Exception, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                return (-1, null, "timed out");
            }
            return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) { return (-1, null, ex.Message); }
    }
}
