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
    internal static RiverThreadList Parse(string json)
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
            threads.Add(new(id, Text(item, "title") is { Length: > 0 } title ? title : "Untitled thread", Text(item, "status") ?? "unknown",
                Text(item, "link") is { } link && link.StartsWith("rivercode://", StringComparison.OrdinalIgnoreCase) ? link : null,
                updated, Text(item, "model")));
        }
        return new(RiverListOutcome.Threads, threads, projectId);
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
/// Asks River Code's <c>t3</c> command, which the desktop app installs in <c>&lt;T3CODE_HOME&gt;/bin</c>. The folder goes
/// in as the working folder, never as an argument, because <c>t3.cmd</c> passes its arguments through cmd.exe.
/// </summary>
internal sealed partial class RiverCodeCli(string command) : IRiverCodeThreads
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    internal string Command => command;

    /// <summary>The installed command, or null when River Code isn't installed for this user.</summary>
    internal static RiverCodeCli? Find()
    {
        string windowsName = "t3.cmd", name = OperatingSystem.IsWindows() ? windowsName : "t3";
        var homes = new List<string>();
        if (Environment.GetEnvironmentVariable("T3CODE_HOME") is { Length: > 0 } home) homes.Add(home);
        homes.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".river-code"));
        foreach (string folder in homes)
        {
            string candidate = Path.Combine(folder, "bin", name);
            if (File.Exists(candidate)) return new(candidate);
        }
        string[] names = OperatingSystem.IsWindows() ? ["rivercode.cmd", "rivercode.exe", windowsName, "t3.exe"] : ["rivercode", "t3"];
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (string candidate in names)
            {
                try { if (Path.IsPathFullyQualified(folder) && File.Exists(Path.Combine(folder, candidate))) return new(Path.Combine(folder, candidate)); }
                catch (ArgumentException) { }
            }
        return null;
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
            try { return RiverThreadList.Parse(output); }
            catch (JsonException) { return RiverThreadList.Unavailable; }
        }
        return (output + error).Contains("No River Code project", StringComparison.Ordinal) ? RiverThreadList.NoProject : RiverThreadList.Unavailable;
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

    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,64}\z")]
    private static partial Regex IdPattern();

    async Task<(int Exit, string? Output, string Error)> Run(string? folder, CancellationToken token, params string[] arguments)
    {
        var info = new ProcessStartInfo(command)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder ?? Path.GetTempPath(),
        };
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
