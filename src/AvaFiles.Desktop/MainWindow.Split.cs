using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    string? otherFolder;
    readonly Stack<string> otherBack = new(), otherForward = new();
    long otherVersion;
    bool otherLoading;
    bool OtherReady => OtherPane.IsVisible && !otherLoading && otherFolder != null && OtherAddress.Text == otherFolder;
    void UpdateAcrossButtons() => AcrossButtons.IsEnabled = OtherReady && !ArchiveLocation.IsArchiveLocation(otherFolder!);
    CancellationTokenSource? otherArchiveLoading;
    Entry[] OtherSelection => OtherFiles.SelectedItems?.OfType<Entry>().Where(e => !e.IsHeading).ToArray() ?? [];

    async void ToggleSplit(object? sender, RoutedEventArgs e)
    {
        bool open = !OtherPane.IsVisible;
        SetSplitPane(open);
        if (open) await BrowseOther(otherFolder ?? tab.Folder);
        else { ClearGitPane(true); SetActivePane(false); otherVersion++; otherArchiveLoading?.Cancel(); Files.Focus(); }
    }

    void SetSplitPane(bool open)
    {
        if (!open && detachedGitPreview?.Source == OtherFiles) DismissDetachedGitPreview(close: true);
        OtherPane.IsVisible = open;
        Workspace.ColumnDefinitions[2].Width = open ? new GridLength(0.78, GridUnitType.Star) : new GridLength(0);
        SplitLabel.Text = open ? "Close split" : "Split";
        AutomationProperties.SetName(SplitButton, SplitLabel.Text);
        ToolTip.SetTip(SplitButton, open ? "Close the second folder pane" : "Show a second folder pane");
        LayoutPreview();
        if (open && Inspector.IsVisible) { InspectorToggle.IsChecked = false; UpdateInspector(); }
    }

    /// <summary>
    /// Selects the refreshed rows for the paths that were selected, in one change. A list can keep the replaced row
    /// selected after its items change, which would leave the same file selected twice and hide the preview.
    /// </summary>
    static void RestoreSelection(ListBox list, IList<Entry> entries, IReadOnlySet<string> paths)
    {
        list.Selection.BeginBatchUpdate();
        try
        {
            list.Selection.Clear();
            for (int index = 0; index < entries.Count; index++)
                if (paths.Contains(entries[index].FullPath)) list.Selection.Select(index);
        }
        finally { list.Selection.EndBatchUpdate(); }
    }

    async Task BrowseOther(string path, int history = 0, string? select = null)
    {
        long version = ++otherVersion;
        otherLoading = true;
        // The list is disabled during the load. Keep keyboard focus in this pane.
        if (OtherFiles.IsKeyboardFocusWithin) OtherPane.Focus();
        OtherFiles.IsEnabled = false;
        UpdateAcrossButtons();
        otherArchiveLoading?.Cancel();
        using var request = new CancellationTokenSource();
        otherArchiveLoading = request;
        try
        {
            string target = ArchiveAwareAddress(path, otherFolder ?? home, home);
            bool hidden = Hidden.IsChecked == true;
            var (folderView, collapsed) = (ViewFor(target), CollapsedSections(true, target));
            var entries = await Task.Run(() => GroupEntries(SortEntries(ArchiveLocation.IsArchiveLocation(target)
                ? ReadArchiveFolder(target, hidden, request.Token)
                : new DirectoryInfo(target).EnumerateFileSystemInfos()
                    .Where(e => hidden || (!e.Name.StartsWith('.') && !e.Attributes.HasFlag(FileAttributes.Hidden))).Select(Entry.Read), folderView),
                folderView, collapsed), request.Token);
            if (version != otherVersion) return;
            otherView = folderView;
            var selected = OtherSelection.Select(e => e.FullPath).ToHashSet();
            bool navigated = otherFolder != target;
            if (navigated)
            {
                if (otherFolder != null) UpdateFolderHistory(otherFolder, history, otherBack, otherForward);
                ClearGitPane(true);
                OtherFiles.ItemsSource = null;
            }
            OtherAddress.Text = otherFolder = target;
            OtherBreadcrumbs.SetLocation(target);
            OtherFiles.ItemsSource = entries;
            RefreshGitPane(target, true);
            if (selected.Count > 0) RestoreSelection(OtherFiles, entries, selected);
            if (select != null)
            {
                OtherFiles.SelectedItem = RevealEntry(OtherFiles, select);
                if (OtherFiles.SelectedItem != null) OtherFiles.ScrollIntoView(OtherFiles.SelectedItem);
            }
            if (navigated) RecordFolderVisit(target);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
        { if (version == otherVersion) { OtherAddress.Text = otherFolder; Status.Text = ex.Message; OfferFileUsers(ex, [DiskPath(path)]); } }
        finally
        {
            if (otherArchiveLoading == request) otherArchiveLoading = null;
            if (version == otherVersion)
            {
                otherLoading = false;
                OtherFiles.IsEnabled = true;
                UpdateAcrossButtons();
                // The pane counts as ready only now, so the status bar can follow it to River Code threads.
                QueueRiverThreads();
                if (OtherPane.IsFocused) OtherFiles.Focus();
            }
        }
        // The view changed while this read ran, for example a second sort change. Read again with the newest one.
        if (version == otherVersion && otherFolder != null && ViewFor(otherFolder) != otherView) await BrowseOther(otherFolder);
    }

    Task RefreshOther() => OtherReady ? BrowseOther(otherFolder!) : Task.CompletedTask;
    async void OtherBack()
    {
        if (OtherReady && otherBack.TryPeek(out var path)) await BrowseOther(path, -1, select: FolderEntryPath(otherFolder!));
    }
    async void OtherForward()
    {
        if (OtherReady && otherForward.TryPeek(out var path)) await BrowseOther(path, 1);
    }
    async void OtherUp(object? sender, RoutedEventArgs e)
    { if (otherFolder != null && ArchiveAwareParent(otherFolder) is { Length: > 0 } parent) await BrowseOther(parent); }
    async void OtherAddressKey(object? sender, KeyEventArgs e)
    { if (e.Key == Key.Enter && OtherAddress.Text is { } path) { e.Handled = true; await BrowseOther(TypedPath.Expand(path, home, SystemFolders.Downloads)); OtherFiles.Focus(); } }
    void OtherDoubleTap(object? sender, TappedEventArgs e)
    { if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) != null) OpenOther(); }
    async void OpenOther()
    {
        if (OtherFiles.SelectedItem is not Entry entry) return;
        try
        {
            if (entry.Folder || (!entry.IsArchiveMember && ArchiveLocation.IsZipFile(entry.FullPath))) await BrowseOther(entry.FullPath);
            else if (entry.IsArchiveMember)
            {
                await Browse(ArchiveAwareParent(entry.FullPath), select: entry.FullPath);
                if (Files.SelectedItem is Entry selected && selected.FullPath == entry.FullPath) OpenArchiveMemberPreview();
            }
            else ShellOpen(entry.FullPath);
        }
        catch (Exception ex) { Status.Text = ex.Message; OfferFileUsers(ex, [entry.FullPath]); }
    }

    void CopyAcross(object? s, RoutedEventArgs e) => TransferAcross(false, false, PrimaryActionSelection);
    void MoveAcross(object? s, RoutedEventArgs e) => TransferAcross(false, true, PrimaryActionSelection);
    async void TransferAcross(bool fromOther, bool move, Entry[]? items = null)
    {
        string? destination = fromOther ? tab.Folder : otherFolder;
        var selected = items ?? (fromOther ? OtherSelection : Selected);
        if (ArchiveActionsBlocked(selected) || (destination != null && ArchiveDestinationBlocked(destination))) return;
        if (fromOther && !PrimaryDestinationReady()) return;
        if (!OtherReady || !Directory.Exists(destination)) { Status.Text = "Open a destination folder in the other pane."; return; }
        if (selected.Length == 0) { Status.Text = "Select files to transfer."; return; }
        if (selected.Any(item => !File.Exists(item.FullPath) && !Directory.Exists(item.FullPath))) { Status.Text = "Only local files can be transferred."; return; }
        await TransferPaths(selected.Select(e => e.FullPath), destination, move, fromOther, move ? "Move" : "Copy");
    }

    bool HandleOtherShortcut(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (ctrl && e.Key is Key.P or Key.W || IsCommandsShortcut(e)) return false;
        if (ctrl && e.Key == Key.L) { OtherAddress.Focus(); OtherAddress.SelectAll(); e.Handled = true; return true; }
        // Never dispatch a secondary-pane key to a primary-pane selection.
        if (!OtherFiles.IsKeyboardFocusWithin) return true;
        Action? action = e.Key switch
        {
            Key.Enter => OpenOther,
            Key.D when ctrl => () => OpenSelectedGitDiff(true),
            Key.C when ctrl => () => PutFiles(OtherSelection, false),
            Key.X when ctrl => () => PutFiles(OtherSelection, true),
            Key.V when ctrl && OtherReady && otherFolder != null => () => PasteInto(otherFolder),
            Key.N when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && OtherReady && otherFolder != null =>
                () => NewFolderIn(otherFolder, other: true),
            Key.Delete when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift =>
                () => DeleteItems(OtherSelection, permanent: e.KeyModifiers == KeyModifiers.Shift, other: true),
            Key.F5 => () => _ = RefreshOther(),
            Key.Back when e.KeyModifiers == KeyModifiers.None => OtherBack,
            Key.Left when e.KeyModifiers == KeyModifiers.Alt => OtherBack,
            Key.Right when e.KeyModifiers == KeyModifiers.Alt => OtherForward,
            Key.Up when e.KeyModifiers == KeyModifiers.Alt => () => OtherUp(this, new()),
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
        return true;
    }
}
