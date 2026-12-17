using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

/// <summary>
/// Shows the selected assistant's threads for the active pane. Its CLI runs off the UI thread,
/// one process at a time, only while this window is active,
/// and mostly from caches: which project a folder belongs to, and each project's threads.
/// </summary>
public partial class MainWindow
{
    internal static Func<string, Task<(CodeAssistant? App, IRiverCodeThreads? Cli)>> ResolveAssistant { get; set; } = CodeAssistant.Resolve;

    /// <summary>How long a project's threads stay current: short while one works.</summary>
    internal static TimeSpan RiverMaxAge(RiverThreadList list) => list.Outcome switch
    {
        RiverListOutcome.Threads when list.Threads.Any(thread => thread.IsLive) => TimeSpan.FromSeconds(15),
        RiverListOutcome.Threads => TimeSpan.FromMinutes(2),
        RiverListOutcome.NoProject => TimeSpan.FromMinutes(10),
        _ => TimeSpan.FromMinutes(1),
    };

    // Folders and projects rarely move, so a folder's project is trusted longer than the project's threads.
    static readonly TimeSpan RiverPlaceAge = TimeSpan.FromMinutes(30);
    static readonly TimeSpan RiverRetry = TimeSpan.FromMinutes(1);
    static readonly StringComparer RiverPaths = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Where a folder belongs: a project's key, or null outside any project.</summary>
    sealed record RiverPlace(string? Key, DateTime At);
    sealed record RiverProject(string? ProjectId, IReadOnlyList<RiverThread> Relevant, TimeSpan MaxAge, DateTime At);

    IRiverCodeThreads? riverCode;
    readonly Dictionary<string, RiverPlace> riverPlaces = new(RiverPaths);
    readonly Dictionary<string, RiverProject> riverProjects = new(RiverPaths);
    CancellationTokenSource assistantSession = new();
    // List and message reads share one gate, so at most one River Code process runs.
    readonly SemaphoreSlim riverGate = new(1, 1);
    CancellationTokenSource? riverDelay, riverTip;
    DispatcherTimer? riverTimer;
    DateTime riverRetryAt;
    string? riverFolder;
    IReadOnlyList<RiverThread> riverShown = [];
    (string Id, DateTimeOffset Updated)? riverTipFor;

    internal IReadOnlyList<RiverThread> RiverThreadsShown => riverShown;
    internal MenuFlyout? RiverMenu { get; private set; }
    /// <summary>Completes once the t3 command was looked for, off the UI thread.</summary>
    internal Task RiverReady { get; private set; } = Task.CompletedTask;

    void InitializeRiverThreads()
    {
        StatusBar.SizeChanged += (_, _) => FitRiverThreads();
        StatusRight.SizeChanged += (_, _) => FitRiverThreads();
        RiverThreadsButton.SizeChanged += (_, _) => FitRiverThreads();
        RiverThreadsButton.PointerEntered += (_, _) => LoadRiverTip(false);
        RiverThreadsButton.GotFocus += (_, e) => LoadRiverTip(e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);
        RiverThreadsButton.LostFocus += (_, _) => ToolTip.SetIsOpen(RiverThreadsButton, false);
        Activated += (_, _) => _ = RefreshRiverThreads(false, TimeSpan.FromSeconds(15));
        Closed += (_, _) => { riverTimer?.Stop(); riverDelay?.Cancel(); assistantSession.Cancel(); };
        LoadAssistant();
    }

    /// <summary>Looks for the t3 command on a worker: a PATH entry on a dead network share must not hold the window.</summary>
    async Task StartRiverThreads(string choice)
    {
        assistantSession.Cancel();
        assistantSession.Dispose();
        assistantSession = new();
        var token = assistantSession.Token;
        riverTimer?.Stop();
        riverDelay?.Cancel();
        RiverMenu?.Hide();
        RiverMenu = null;
        ToolTip.SetIsOpen(RiverThreadsButton, false);
        ToolTip.SetTip(RiverThreadsButton, null);
        riverTipFor = null;
        riverRetryAt = default;
        riverPlaces.Clear();
        riverProjects.Clear();
        riverFolder = null;
        riverCode = null;
        assistant = null;
        ShowRiverThreads();
        UpdateAssistantCommands();
        if (choice == "disabled") return;
        try
        {
            var found = await Task.Run(() => ResolveAssistant(choice), token);
            if (token.IsCancellationRequested) return;
            (assistant, riverCode) = found;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = ex.Message; return; }
        UpdateAssistantCommands();
        if (riverCode == null) return;
        // The tick does nothing while the window is inactive. Otherwise it compares times unless a reply is due.
        riverTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) =>
        {
            if (IsActive) _ = RefreshRiverThreads(false);
        });
        riverTimer.Start();
        QueueRiverThreads();
    }

    string? RiverTargetFolder()
    {
        string? folder = otherPaneActive && OtherReady ? otherFolder : tab.Folder;
        if (Sftp.IsRemote(folder)) return null;
        if (folder != null && ArchiveLocation.IsArchiveLocation(folder))
            folder = ArchiveLocation.Parse(folder) is { } archive ? Path.GetDirectoryName(archive.ArchivePath) : null;
        return folder;
    }

    /// <summary>Follows the active pane's folder: shows what is known at once, and asks after the user settles.</summary>
    void QueueRiverThreads()
    {
        if (riverCode == null) return;
        string? folder = RiverTargetFolder();
        if (folder != null && riverFolder != null && RiverPaths.Equals(folder, riverFolder)) return;
        riverFolder = folder;
        ShowRiverThreads();
        riverDelay?.Cancel();
        var delay = riverDelay = new();
        // A folder already shown through its parent's project can wait longer: quick browsing then starts nothing.
        bool provisional = folder != null && !riverPlaces.ContainsKey(folder) && riverShown.Count > 0;
        _ = RefreshAfterPause(provisional ? 1500 : 400, delay.Token);
    }

    async Task RefreshAfterPause(int milliseconds, CancellationToken token)
    {
        try { await Task.Delay(milliseconds, token); }
        catch (OperationCanceledException) { return; }
        await RefreshRiverThreads(false);
    }

    /// <summary>The project shown for a folder: its own, else, until its own is known, the nearest parent's.</summary>
    RiverProject? RiverProjectFor(string folder)
    {
        if (riverPlaces.TryGetValue(folder, out var place))
            return place.Key != null ? riverProjects.GetValueOrDefault(place.Key) : null;
        for (string? parent = Path.GetDirectoryName(folder); parent != null; parent = Path.GetDirectoryName(parent))
            if (riverPlaces.TryGetValue(parent, out var above) && above.Key != null)
                return riverProjects.GetValueOrDefault(above.Key);
        return null;
    }

    /// <summary>
    /// Asks River Code when the current folder's project isn't known, or its threads are older than they may be. A
    /// project's threads are then read by its id, from any of its folders.
    /// </summary>
    internal async Task RefreshRiverThreads(bool force, TimeSpan? maxAge = null)
    {
        if (riverCode is not { } cli || riverFolder is not { } folder) { ShowRiverThreads(); return; }
        var now = DateTime.UtcNow;
        if (!force && (!IsActive || now < riverRetryAt)) { ShowRiverThreads(); return; }
        string? key = null, projectId = null;
        if (riverPlaces.TryGetValue(folder, out var place) && now - place.At < (place.Key == null ? RiverMaxAge(RiverThreadList.NoProject) : RiverPlaceAge))
        {
            if (place.Key == null) { ShowRiverThreads(); return; }
            if (riverProjects.TryGetValue(place.Key, out var known))
            {
                if (!force && now - known.At < (maxAge ?? known.MaxAge)) { ShowRiverThreads(); return; }
                (key, projectId) = (place.Key, known.ProjectId);
            }
        }
        if (!riverGate.Wait(0)) return;
        RiverThreadList list;
        var token = assistantSession.Token;
        try { list = await Task.Run(() => cli.List(folder, projectId, token), token); }
        catch (OperationCanceledException) { return; }
        catch (Exception) { list = RiverThreadList.Unavailable; }
        finally { riverGate.Release(); }
        if (token.IsCancellationRequested) return;
        now = DateTime.UtcNow;
        switch (list.Outcome)
        {
            // River Code isn't answering: wait before asking for any folder again.
            case RiverListOutcome.Unavailable:
                riverRetryAt = now + RiverRetry;
                break;
            // A project asked for by id is gone: find the folder's project again on the next tick.
            case RiverListOutcome.NoProject when key != null:
                riverPlaces.Remove(folder);
                riverProjects.Remove(key);
                break;
            case RiverListOutcome.NoProject:
                Remember(riverPlaces, folder, new RiverPlace(null, now));
                break;
            default:
                // A project with no threads has no id in the reply: key it by the folder that found it.
                key = list.ProjectId != null ? "project:" + list.ProjectId : key ?? "folder:" + folder;
                Remember(riverPlaces, folder, new RiverPlace(key, now));
                Remember(riverProjects, key, new RiverProject(list.ProjectId ?? projectId, list.Relevant(DateTimeOffset.UtcNow), RiverMaxAge(list), now));
                break;
        }
        ShowRiverThreads();
        // The user may have moved on while River Code answered.
        if (riverFolder != null && !RiverPaths.Equals(riverFolder, folder)) await RefreshRiverThreads(false);
    }

    static void Remember<T>(Dictionary<string, T> cache, string key, T value)
    {
        if (cache.Count >= 128 && !cache.ContainsKey(key)) cache.Remove(cache.Keys.First());
        cache[key] = value;
    }

    void ShowRiverThreads()
    {
        var now = DateTimeOffset.UtcNow;
        riverShown = riverFolder != null && RiverProjectFor(riverFolder) is { } project ? project.Relevant : [];
        if (riverShown is [var first, ..])
        {
            string state = first.Describe(now);
            RiverThreadTitle.Text = first.Title;
            RiverThreadStatus.Text = state;
            RiverThreadMore.Text = $"+{riverShown.Count - 1}";
            RiverThreadMore.IsVisible = riverShown.Count > 1;
            string kind = RiverClass(first);
            foreach (var name in new[] { "waiting", "active", "completed", "stopped" })
            {
                RiverThreadDot.Classes.Set(name, kind == name);
                RiverThreadStatus.Classes.Set(name, kind == name);
            }
            string more = riverShown.Count > 1 ? $", and {riverShown.Count - 1} more" : "";
            AutomationProperties.SetName(RiverThreadsButton, $"{assistant?.Name} thread: {first.Title}, {state}{more}");
            if (riverTipFor != (first.Id, first.Updated))
            {
                riverTipFor = null;
                ToolTip.SetTip(RiverThreadsButton, RiverTip(first, state, null));
            }
        }
        FitRiverThreads();
    }

    static string RiverClass(RiverThread thread) => thread.State switch
    {
        RiverThreadState.Waiting => "waiting", RiverThreadState.Active => "active",
        RiverThreadState.Completed => "completed", RiverThreadState.Stopped => "stopped", _ => "",
    };

    string RiverTip(RiverThread thread, string state, string? message)
    {
        string text = $"{thread.Title}\n{state}{(thread.Model is { } model ? " · " + model : "")}";
        if (message is { Length: > 0 })
            text += "\n\n" + (message.Length > 400 ? message[..400].TrimEnd() + "…" : message);
        return text + (riverShown.Count > 1 ? $"\n\nChoose from {riverShown.Count} threads" : $"\n\nOpen in {assistant?.Name}");
    }

    /// <summary>
    /// Centers the thread over the status bar when it fits between the status text and the Git and transfer controls,
    /// which sit in an Auto column so their width is their full width. The status text then stops short of the thread.
    /// </summary>
    void FitRiverThreads()
    {
        double width = StatusBar.Bounds.Width;
        double room = width - 2 * Math.Max(StatusRight.DesiredSize.Width, 150) - 16;
        bool fits = riverShown.Count > 0 && room >= 90;
        if (fits)
        {
            RiverThreadsButton.MaxWidth = Math.Min(room, 420);
            RiverThreadTitle.MaxWidth = Math.Max(0, RiverThreadsButton.MaxWidth - 150);
            double shown = RiverThreadsButton.Bounds.Width > 0 ? Math.Min(RiverThreadsButton.Bounds.Width, RiverThreadsButton.MaxWidth) : RiverThreadsButton.MaxWidth;
            Status.MaxWidth = Math.Max(0, (width - shown) / 2 - 8);
        }
        else Status.MaxWidth = double.PositiveInfinity;
        RiverThreadsButton.IsVisible = fits;
    }

    /// <summary>Reads the latest message only when the user points at or focuses the thread, and shows it on keyboard focus.</summary>
    async void LoadRiverTip(bool show)
    {
        if (show) ToolTip.SetIsOpen(RiverThreadsButton, true);
        if (riverCode is not { } cli || riverShown is not [var first, ..] || riverTipFor == (first.Id, first.Updated)) return;
        var key = (first.Id, first.Updated);
        riverTipFor = key;
        riverTip?.Cancel();
        var request = riverTip = CancellationTokenSource.CreateLinkedTokenSource(assistantSession.Token);
        string? message;
        try
        {
            await riverGate.WaitAsync(request.Token);
            try { message = await Task.Run(() => cli.LastMessage(first.Id, request.Token)); }
            finally { riverGate.Release(); }
        }
        catch (Exception)
        {
            if (riverTip == request && riverTipFor == key) riverTipFor = null;
            return;
        }
        if (!request.IsCancellationRequested && riverTipFor == key && riverShown is [var still, ..] && still.Id == first.Id)
            ToolTip.SetTip(RiverThreadsButton, RiverTip(first, first.Describe(DateTimeOffset.UtcNow), message));
    }

    void RiverThreadsClick(object? sender, RoutedEventArgs e)
    {
        if (riverShown.Count == 1) { OpenRiverThread(riverShown[0]); return; }
        var now = DateTimeOffset.UtcNow;
        var flyout = RiverMenu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var thread in riverShown)
        {
            var item = new MenuItem { Header = $"{thread.Title}   {thread.Describe(now)}", IsEnabled = thread.Link != null };
            item.Click += (_, _) => OpenRiverThread(thread);
            flyout.Items.Add(item);
        }
        flyout.ShowAt(RiverThreadsButton);
    }

    Choice[] RiverThreadChoices()
    {
        var now = DateTimeOffset.UtcNow;
        return riverShown.Select(thread => new Choice($"{assistant?.Name} thread: {thread.Title} · {thread.Describe(now)}", () => OpenRiverThread(thread))).ToArray();
    }

    async void OpenRiverThread(RiverThread thread)
    {
        if (assistant is not { } app || !riverShown.Contains(thread)) return;
        bool opened;
        try { opened = thread.Link != null && await OpenRiverCode(new Uri(thread.Link)); }
        catch (Exception) { opened = false; }
        if (assistant == app) Status.Text = opened ? $"Opened “{thread.Title}” in {app.Name}." : $"Could not open the thread in {app.Name}.";
    }
}
