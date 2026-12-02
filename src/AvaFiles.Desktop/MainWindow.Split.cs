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
    long otherVersion;
    bool otherLoading;
    bool OtherReady => OtherPane.IsVisible && !otherLoading && otherFolder != null && OtherAddress.Text == otherFolder;
    void UpdateAcrossButtons() => AcrossButtons.IsEnabled = OtherReady && !ArchiveLocation.IsArchiveLocation(otherFolder!);
    CancellationTokenSource? otherArchiveLoading;
    Entry[] OtherSelection => OtherFiles.SelectedItems?.OfType<Entry>().ToArray() ?? [];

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
        SplitButton.Content = open ? "Close split" : "Split";
        LayoutPreview();
        if (open && Inspector.IsVisible) { InspectorToggle.IsChecked = false; UpdateInspector(); }
    }

    async Task BrowseOther(string path)
    {
        long version = ++otherVersion;
        otherLoading = true;
        OtherFiles.IsEnabled = false;
        UpdateAcrossButtons();
        otherArchiveLoading?.Cancel();
        using var request = new CancellationTokenSource();
        otherArchiveLoading = request;
        try
        {
            string target = ArchiveAwareAddress(path, otherFolder ?? home, home);
            bool hidden = Hidden.IsChecked == true;
            var entries = await Task.Run(() => SortEntries(ArchiveLocation.IsArchiveLocation(target)
                ? ReadArchiveFolder(target, hidden, request.Token)
                : new DirectoryInfo(target).EnumerateFileSystemInfos()
                    .Where(e => hidden || (!e.Name.StartsWith('.') && !e.Attributes.HasFlag(FileAttributes.Hidden))).Select(Entry.Read)),
                request.Token);
            if (version != otherVersion) return;
            bool navigated = otherFolder != target;
            if (navigated) ClearGitPane(true);
            OtherAddress.Text = otherFolder = target;
            OtherBreadcrumbs.SetLocation(target);
            var selected = OtherSelection.Select(e => e.FullPath).ToHashSet();
            OtherFiles.ItemsSource = entries;
            RefreshGitPane(target, true);
            foreach (var item in entries.Where(item => selected.Contains(item.FullPath))) OtherFiles.SelectedItems?.Add(item);
            if (navigated) RecordFolderVisit(target);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
        { if (version == otherVersion) { OtherAddress.Text = otherFolder; Status.Text = ex.Message; } }
        finally
        {
            if (otherArchiveLoading == request) otherArchiveLoading = null;
            if (version == otherVersion)
            {
                otherLoading = false;
                OtherFiles.IsEnabled = true;
                UpdateAcrossButtons();
            }
        }
    }

    Task RefreshOther() => OtherReady ? BrowseOther(otherFolder!) : Task.CompletedTask;
    async void OtherUp(object? sender, RoutedEventArgs e)
    { if (otherFolder != null && ArchiveAwareParent(otherFolder) is { Length: > 0 } parent) await BrowseOther(parent); }
    async void OtherAddressKey(object? sender, KeyEventArgs e)
    { if (e.Key == Key.Enter && OtherAddress.Text is { } path) { e.Handled = true; await BrowseOther(path); OtherFiles.Focus(); } }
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
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(entry.FullPath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void CopyAcross(object? s, RoutedEventArgs e) => TransferAcross(false, false);
    void MoveAcross(object? s, RoutedEventArgs e) => TransferAcross(false, true);
    async void TransferAcross(bool fromOther, bool move)
    {
        string? destination = fromOther ? tab.Folder : otherFolder;
        var selected = fromOther ? OtherSelection : Selected;
        if (ArchiveActionsBlocked(selected) || (destination != null && ArchiveDestinationBlocked(destination))) return;
        if (fromOther && !PrimaryDestinationReady()) return;
        if (!OtherReady || !Directory.Exists(destination)) { Status.Text = "Open a destination folder in the other pane."; return; }
        if (selected.Length == 0) { Status.Text = "Select files to transfer."; return; }
        if (selected.Any(item => !File.Exists(item.FullPath) && !Directory.Exists(item.FullPath))) { Status.Text = "Only local files can be transferred."; return; }
        await ChangeFiles(move ? "Moving…" : "Copying…", () =>
        {
            foreach (var path in FileActions.TopLevel(selected.Select(e => e.FullPath))) FileActions.Transfer(path, destination, move);
        });
        await RefreshOther();
    }

    bool HandleOtherShortcut(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (ctrl && e.Key is Key.P or Key.W) return false;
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
            Key.F5 => () => _ = RefreshOther(),
            Key.Up when e.KeyModifiers == KeyModifiers.Alt => () => OtherUp(this, new()),
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
        return true;
    }
}
