using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    internal FileDrag PrimaryDrag { get; private set; } = null!;
    internal FileDrag OtherDrag { get; private set; } = null!;
    StyledElement? dropHighlight;
    readonly DispatcherTimer dragScroll = new() { Interval = TimeSpan.FromMilliseconds(40) };
    ScrollViewer? dragScrollViewer;
    double dragScrollStep;

    void InitializeFileDrag()
    {
        PrimaryDrag = new(Files, PackageDrag, QueueRename);
        OtherDrag = new(OtherFiles, PackageDrag, QueueRename);
        AcceptDrops(Files, e => PaneDropTarget(Files, e), e => ScrollNearEdge(Files, e));
        AcceptDrops(OtherFiles, e => PaneDropTarget(OtherFiles, e), e => ScrollNearEdge(OtherFiles, e));
        dragScroll.Tick += (_, _) => ScrollDrag();
    }

    void AcceptCrumbDrops(Button part, string path) => AcceptDrops(part, _ => (path, part));

    /// <summary>Scrolls a pane while a drag hovers near its top or bottom edge, faster nearer the edge.</summary>
    void ScrollNearEdge(ListBox list, DragEventArgs? e)
    {
        const double edge = 32;
        dragScrollStep = 0;
        if (e != null && list.Scroll is ScrollViewer viewer &&
            viewer.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault() is { } presenter)
        {
            double y = e.GetPosition(presenter).Y, height = presenter.Bounds.Height;
            double depth = y < edge ? y - edge : y > height - edge ? y - (height - edge) : 0;
            dragScrollStep = Math.Clamp(depth, -edge, edge) * 0.75;
            dragScrollViewer = viewer;
        }
        if (dragScrollStep == 0) dragScroll.Stop();
        else if (!dragScroll.IsEnabled) dragScroll.Start();
    }

    void ScrollDrag()
    {
        if (dragScrollViewer is not { } viewer || dragScrollStep == 0 || !viewer.IsEffectivelyVisible) { dragScroll.Stop(); return; }
        double limit = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        double offset = Math.Clamp(viewer.Offset.Y + dragScrollStep, 0, limit);
        if (offset == viewer.Offset.Y) { dragScroll.Stop(); return; }
        // The row under the pointer changes as the pane scrolls. The next drag event highlights the new one.
        SetDropHighlight(null);
        viewer.Offset = new(viewer.Offset.X, offset);
    }

    async Task<IDataTransfer?> PackageDrag(Entry[] entries)
    {
        if (entries.Length == 0 || ArchiveActionsBlocked(entries)) return null;
        var transfer = new DataTransfer();
        foreach (string path in FileActions.TopLevel(entries.Select(entry => entry.FullPath)))
        {
            var item = new DataTransferItem();
            item.Set(FileDrag.PathFormat, path);
            try
            {
                // File items let Explorer and other apps accept the drop.
                IStorageItem? storage = Directory.Exists(path) ? await StorageProvider.TryGetFolderFromPathAsync(path)
                    : await StorageProvider.TryGetFileFromPathAsync(path);
                if (storage != null) item.SetFile(storage);
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException) { }
            transfer.Add(item);
        }
        return transfer;
    }

    /// <summary>A folder row takes the drop. Anywhere else in the pane drops into the folder the pane shows.</summary>
    (string Folder, StyledElement? Highlight)? PaneDropTarget(ListBox list, DragEventArgs e)
    {
        var row = (e.Source as Visual)?.GetVisualAncestors().Prepend((Visual)e.Source!).OfType<ListBoxItem>().FirstOrDefault();
        if (row?.DataContext is Entry { Folder: true, IsArchiveMember: false } entry && !ArchiveLocation.IsArchiveLocation(entry.FullPath))
            return (entry.FullPath, row);
        // While the primary pane loads another folder, tab.Folder still names the folder being left.
        string? folder = list == Files ? (!results && displayedTab == tab && loading == null && Address.Text == tab.Folder ? tab.Folder : null)
            : OtherReady ? otherFolder : null;
        return folder == null || ArchiveLocation.IsArchiveLocation(folder) ? null : (folder, null);
    }

    void AcceptDrops(Control control, Func<DragEventArgs, (string Folder, StyledElement? Highlight)?> target,
        Action<DragEventArgs?>? hover = null)
    {
        DragDrop.SetAllowDrop(control, true);
        void Over(object? sender, DragEventArgs e)
        {
            hover?.Invoke(e);
            var found = target(e);
            var effect = !busy && found is { } drop && !ArchiveLocation.IsArchiveLocation(drop.Folder) ? DropEffect(e, drop.Folder, out _) : DragDropEffects.None;
            SetDropHighlight(effect == DragDropEffects.None ? null : found?.Highlight);
            e.DragEffects = effect;
            e.Handled = true;
        }
        control.AddHandler(DragDrop.DragEnterEvent, Over);
        control.AddHandler(DragDrop.DragOverEvent, Over);
        control.AddHandler(DragDrop.DragLeaveEvent, (_, e) => { hover?.Invoke(null); SetDropHighlight(null); e.Handled = true; });
        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            hover?.Invoke(null);
            SetDropHighlight(null);
            e.Handled = true;
            if (busy || target(e) is not { } drop || ArchiveLocation.IsArchiveLocation(drop.Folder)) { e.DragEffects = DragDropEffects.None; return; }
            var effect = DropEffect(e, drop.Folder, out var paths);
            // Ava Files performs a move itself and reports None, as Explorer does for an optimized move. A source that
            // receives Move deletes its originals, and the move here finishes only after this handler returns.
            e.DragEffects = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            if (effect != DragDropEffects.None) DropInto(drop.Folder, paths, effect == DragDropEffects.Move);
        });
    }

    void SetDropHighlight(StyledElement? element)
    {
        if (dropHighlight == element) return;
        dropHighlight?.Classes.Remove("drop-target");
        dropHighlight = element;
        element?.Classes.Add("drop-target");
    }

    static string[] DraggedPaths(IDataTransfer data)
    {
        if (data.TryGetValues(FileDrag.PathFormat) is { Length: > 0 } own) return own;
        if (data.TryGetFiles() is not { Length: > 0 } files) return [];
        var paths = files.Select(file => file.TryGetLocalPath()).ToArray();
        return paths.All(path => path != null && Path.IsPathFullyQualified(path))
            ? paths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!))).ToArray() : [];
    }

    /// <summary>
    /// Chooses Move on the same drive and Copy across drives, as Explorer does. Ctrl forces Copy and Shift forces Move.
    /// A folder cannot take itself, its own contents, or an item that is already in it.
    /// </summary>
    static DragDropEffects DropEffect(DragEventArgs e, string folder, out string[] paths)
    {
        paths = DraggedPaths(e.DataTransfer);
        if (paths.Length == 0) return DragDropEffects.None;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        folder = Path.TrimEndingDirectorySeparator(folder);
        foreach (string path in paths)
            if (string.Equals(path, folder, comparison) || IsInside(folder, path) ||
                string.Equals(Path.GetDirectoryName(path), folder, comparison))
                return DragDropEffects.None;
        var allowed = e.DragEffects & (DragDropEffects.Copy | DragDropEffects.Move);
        // An explicit Ctrl or Shift is never swapped for the other effect.
        if ((e.KeyModifiers & KeyModifiers.Control) != 0) return allowed & DragDropEffects.Copy;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0) return allowed & DragDropEffects.Move;
        string? volume = Volume(folder);
        var wanted = volume != null && paths.All(path => string.Equals(Volume(path), volume, comparison)) ? DragDropEffects.Move : DragDropEffects.Copy;
        return (allowed & wanted) != 0 ? wanted : allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : allowed;
    }

    /// <summary>The mount point that holds a path. Every Unix path shares the root "/", so a drive root alone cannot tell volumes apart.</summary>
    static string? Volume(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            return DriveInfo.GetDrives().Select(drive => drive.Name)
                .Where(mount => path.StartsWith(mount, comparison) || string.Equals(Path.TrimEndingDirectorySeparator(mount), path, comparison))
                .MaxBy(mount => mount.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    async void DropInto(string folder, string[] paths, bool move)
    {
        if (busy) { Status.Text = "A file operation is already running."; return; }
        try
        {
            var transfers = paths.Select(path => ((string?)path, (IStorageFile?)null, FileActions.Child(folder, Path.GetFileName(path)))).ToList();
            var sources = paths.ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            int count = sources.Count;
            string name = Path.GetFileName(folder) is { Length: > 0 } leaf ? leaf : folder;
            string done = $"{(move ? "Moved" : "Copied")} {count} {(count == 1 ? "item" : "items")} to {name}.";
            await TransferInto(folder, transfers, sources, move, OtherFiles.IsKeyboardFocusWithin, move ? "Move" : "Copy", done, moved: null);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
