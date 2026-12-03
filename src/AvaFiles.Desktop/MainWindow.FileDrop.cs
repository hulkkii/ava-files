using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    internal FileDrag PrimaryDrag { get; private set; } = null!;
    internal FileDrag OtherDrag { get; private set; } = null!;
    StyledElement? dropHighlight;

    void InitializeFileDrag()
    {
        PrimaryDrag = new(Files, PackageDrag);
        OtherDrag = new(OtherFiles, PackageDrag);
        AcceptDrops(Files, e => PaneDropTarget(Files, e));
        AcceptDrops(OtherFiles, e => PaneDropTarget(OtherFiles, e));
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
        string? folder = list == Files ? (!results && displayedTab == tab ? tab.Folder : null) : OtherReady ? otherFolder : null;
        return folder == null || ArchiveLocation.IsArchiveLocation(folder) ? null : (folder, null);
    }

    void AcceptDrops(Control control, Func<DragEventArgs, (string Folder, StyledElement? Highlight)?> target)
    {
        DragDrop.SetAllowDrop(control, true);
        void Over(object? sender, DragEventArgs e)
        {
            var found = target(e);
            var effect = found is { } drop ? DropEffect(e, drop.Folder, out _) : DragDropEffects.None;
            SetDropHighlight(effect == DragDropEffects.None ? null : found?.Highlight);
            e.DragEffects = effect;
            e.Handled = true;
        }
        control.AddHandler(DragDrop.DragEnterEvent, Over);
        control.AddHandler(DragDrop.DragOverEvent, Over);
        control.AddHandler(DragDrop.DragLeaveEvent, (_, e) => { SetDropHighlight(null); e.Handled = true; });
        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            SetDropHighlight(null);
            e.Handled = true;
            if (target(e) is not { } drop) { e.DragEffects = DragDropEffects.None; return; }
            var effect = DropEffect(e, drop.Folder, out var paths);
            e.DragEffects = effect;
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
        var wanted = (e.KeyModifiers & KeyModifiers.Control) != 0 ? DragDropEffects.Copy
            : (e.KeyModifiers & KeyModifiers.Shift) != 0 ? DragDropEffects.Move
            : paths.All(path => string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(folder), comparison)) ? DragDropEffects.Move
            : DragDropEffects.Copy;
        return (allowed & wanted) != 0 ? wanted : allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : allowed;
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
