using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    sealed class GitPane
    {
        public CancellationTokenSource? Request;
        public GitWorkspace? Snapshot;
        public string? Error;
    }

    readonly GitPane primaryGit = new(), secondaryGit = new();
    bool otherPaneActive;

    void InitializeGitStatus()
    {
        GitChangesList.AddHandler(KeyDownEvent, GitChangeKey, RoutingStrategies.Tunnel);
        OtherPane.GotFocus += (_, _) => SetActivePane(true);
        Listing.GotFocus += (_, _) => SetActivePane(false, folderTree: false);
        NavigationBar.GotFocus += (_, _) => SetActivePane(false);
        SearchTools.GotFocus += (_, _) => SetActivePane(false);
        Sidebar.GotFocus += (_, _) => { if (!SftpButton.IsKeyboardFocusWithin) SetActivePane(false); };
        Tabs.GotFocus += (_, _) => SetActivePane(false);
        Activated += (_, _) =>
        {
            if (displayedTab == tab) RefreshGitPane(tab.Folder, false);
            if (OtherReady) RefreshGitPane(otherFolder!, true);
        };
        Closed += (_, _) => { ClearGitPane(false); ClearGitPane(true); };
    }

    void ClearGitPane(bool other)
    {
        var pane = other ? secondaryGit : primaryGit;
        pane.Request?.Cancel();
        pane.Request = null;
        pane.Snapshot = null;
        pane.Error = null;
        if (otherPaneActive == other)
        {
            GitSummary.Flyout?.Hide();
            UpdateGitSummary();
        }
    }

    void SetActivePane(bool other, bool? folderTree = null)
    {
        bool changed = otherPaneActive != other;
        bool follow = changed && FollowFolder.IsChecked;
        otherPaneActive = other;
        if (follow && !Sidebar.IsKeyboardFocusWithin) BuildSidebar();
        if (folderTree is { } tree && folderTreeActive != tree)
        {
            folderTreeActive = tree;
            changed = true;
        }
        if (changed) UpdateSelectionActions();
        UpdateGitSummary();
        QueueRiverThreads();
    }

    void UpdateGitSummary()
    {
        var pane = otherPaneActive ? secondaryGit : primaryGit;
        var repo = pane.Snapshot;
        GitSummary.IsVisible = repo != null || pane.Error != null;
        GitSummary.Content = repo != null ? $"{repo.Branch} · {repo.Changes.Count:N0} changed" : "Git unavailable";
        ToolTip.SetTip(GitSummary, pane.Error ?? $"Show worktree changes · {repo?.Root}");
    }

    async void RefreshGitPane(string folder, bool other)
    {
        if (Sftp.IsRemote(folder)) { ClearGitPane(other); return; }
        QueueRiverThreads();
        var pane = other ? secondaryGit : primaryGit;
        pane.Request?.Cancel();
        using var request = new CancellationTokenSource();
        pane.Request = request;
        GitWorkspace? snapshot = null;
        string? error = null;
        try
        {
            snapshot = await Task.Run(() => GitWorkspace.ReadAsync(folder, request.Token), request.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
        finally { if (pane.Request == request) pane.Request = null; }
        if (request.IsCancellationRequested) return;
        pane.Snapshot = snapshot;
        pane.Error = error;
        if (otherPaneActive == other) UpdateGitSummary();
        var list = other ? OtherFiles : Files;
        bool selectionChanged = false;
        foreach (var entry in !other && results ? (IEnumerable<Entry>)rows : ListingEntries(list))
            if (entry.ApplyGit(snapshot) && ReferenceEquals(list.SelectedItem, entry)) selectionChanged = true;
        if (!other && selectionChanged) UpdateInspector();
        else if (!other && FolderPreview.IsVisible) UpdateFolderGit();
    }

    sealed record ChangedPath(string Root, GitChange Change)
    {
        public override string ToString() => $"{Change.Code}   {Path.GetRelativePath(Root, Change.Path)}";
    }

    void LoadGitChanges(object? sender, EventArgs e)
    {
        var pane = otherPaneActive ? secondaryGit : primaryGit;
        var repo = pane.Snapshot;
        var changes = repo?.Changes.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .Select(c => new ChangedPath(repo.Root, c)).ToArray() ?? [];
        GitChangesTitle.Text = pane.Error ?? (changes.Length == 0 ? $"Clean worktree · {repo?.Root}" : $"Changes · {repo?.Root}");
        GitChangesList.ItemsSource = changes;
        GitChangesList.SelectedIndex = changes.Length == 0 ? -1 : 0;
        PreviewChange.IsVisible = GitChangesList.IsVisible = changes.Length > 0;
    }

    void FocusGitChanges(object? sender, EventArgs e) => GitChangesList.Focus();
    void GitChangeDoubleTapped(object? sender, TappedEventArgs e) => PreviewGitChange(sender, e);
    void GitChangeKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; PreviewGitChange(sender, e); }
    }

    void PreviewGitChange(object? sender, RoutedEventArgs e)
    {
        if (GitChangesList.SelectedItem is not ChangedPath file) return;
        var source = otherPaneActive ? OtherFiles : Files;
        GitSummary.Flyout?.Hide();
        ShowGitDiff(file.Root, file.Change, source);
    }
}
