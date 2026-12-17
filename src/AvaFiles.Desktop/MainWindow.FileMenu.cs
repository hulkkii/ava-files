using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    internal static string[] ExplorerSelection(Entry[] selection)
    {
        if (selection.Length == 0 || selection.Any(e => e.IsArchiveMember || e.IsRemote)) return [];
        var paths = selection.Select(e => e.FullPath).Distinct(StringComparer.Ordinal).ToArray();
        // BHID_SFUIObject requires a flat shell item array. Recursive search can select several parents.
        var parent = Path.GetDirectoryName(paths[0]);
        return parent != null && paths.All(path => StringComparer.Ordinal.Equals(Path.GetDirectoryName(path), parent))
            ? paths : [];
    }

    /// <summary>
    /// Attaches the item menu, and the folder menu for a right-click on empty space.
    /// <paramref name="backgroundFolder"/> returns the folder the pane shows, or null while it loads or shows search results.
    /// </summary>
    void AttachFileMenu(ListBox list, ContextMenu fallback, Action updateCommands,
        ContextMenu background, Func<string?> backgroundFolder, Action<string> updateBackground)
    {
        Entry[] Selection() => list == OtherFiles ? OtherSelection : Selected;
        AttachItemMenu(list, fallback, Selection, () => list.ContainerFromIndex(list.SelectedIndex), updateCommands,
            afterShell: () => { if (list == OtherFiles && OtherReady) _ = RefreshOther(); },
            background: e =>
            {
                if (backgroundFolder() is { } folder) ShowFolderMenu(list, e, background, folder, updateBackground);
            });
    }

    void AttachItemMenu(Control host, ContextMenu fallback, Func<Entry[]> selection, Func<Control?> selectedRow,
        Action updateCommands, Action afterShell, Action<ContextRequestedEventArgs>? background = null)
    {
        host.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift) return;
            e.Handled = true;
            (selectedRow() ?? host).RaiseEvent(new ContextRequestedEventArgs
                { RoutedEvent = ContextRequestedEvent });
        }, RoutingStrategies.Tunnel);
        // Subscribe before setting ContextMenu so Avalonia can open the fallback on an unhandled request.
        host.ContextRequested += (_, e) =>
        {
            var items = selection();
            if (items.Length == 0)
            {
                e.Handled = true;
                background?.Invoke(e);
                return;
            }
            if (!OperatingSystem.IsWindows() || TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle)
                return;
            var paths = ExplorerSelection(items);
            if (paths.Length == 0) return;
            if (!e.TryGetPosition(host, out var position))
            {
                var row = selectedRow();
                position = row?.TranslatePoint(new Point(18, Math.Min(row.Bounds.Height, 24)), host) ?? new Point(18, 12);
            }
            var point = host.PointToScreen(position);
            updateCommands();
            var commands = fallback.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
            try
            {
                WindowsFileMenu.ApplyTheme(this);
                using var shell = WindowsFileMenu.Create(paths, WindowsFileMenu.ShiftPressed());
                shell.AddAppCommands(commands);
                e.Handled = true;
                var id = shell.Choose(this, handle.Handle, point);
                if (id == 0) return;
                int index = WindowsFileMenu.AppCommandIndex(id);
                if (index < 0)
                {
                    // Preserve in-app folder/ZIP navigation and the app's cut/paste clipboard format.
                    string? label = shell.Verb(id)?.ToLowerInvariant() switch
                    {
                        "open" when items is [var item] && (item.Folder || ArchiveLocation.IsZipFile(item.FullPath)) => "Open",
                        "cut" => "Cut", "copy" => "Copy", "rename" => "Rename", _ => null
                    };
                    index = Array.FindIndex(commands, command => Equals(command.Header, label));
                    if (index < 0)
                    {
                        shell.Invoke(id, handle.Handle, point);
                        afterShell();
                        return;
                    }
                }
                // TrackPopupMenuEx pumps messages. The folder or selection can change while the menu is open.
                if (index < commands.Length && commands[index].IsEnabled &&
                    ExplorerSelection(selection()).SequenceEqual(paths, StringComparer.Ordinal))
                    commands[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Status.Text = $"Windows file menu: {ex.Message}";
            }
        };
        fallback.Opening += (_, e) =>
        {
            if (selection().Length == 0) e.Cancel = true;
            else updateCommands();
        };
        host.ContextMenu = fallback;
    }

    ContextMenu PrimaryItemMenu(bool folderTree, out Action update)
    {
        Entry[] Items() => folderTree ? FolderTreeSelection : Selected;
        Entry? Current() => folderTree ? CurrentFolderTreeEntry : Files.SelectedItem as Entry;
        string[] menuPaths = [];
        MenuItem Command(string label, Action action) => Menu(label, () =>
        {
            if (!folderTree || Items().Select(entry => entry.FullPath).SequenceEqual(menuPaths, StringComparer.Ordinal)) action();
        });
        var physical = new[]
        {
            Command("Open in editor at line   Ctrl+E", () => EditEntry(Current())),
            Command("Copy to other pane", () => TransferAcross(false, false, Items())),
            Command("Move to other pane", () => TransferAcross(false, true, Items())),
            Command("Cut", () => PutFiles(Items(), true)), Command("Copy", () => PutFiles(Items(), false)),
            Command("Move to…", () => MoveEntries(Items())), Command("Rename", () => RenameEntries(Items(), folderTree ? null : Files)),
            Command("Delete…", () => DeleteItems(Items(), permanent: false))
        };
        var diff = Command("Preview Git diff   Ctrl+D", () => { if (folderTree) OpenFolderTreeDiff(); else OpenSelectedGitDiff(false); });
        update = () =>
        {
            var items = Items();
            if (folderTree) menuPaths = items.Select(entry => entry.FullPath).ToArray();
            bool writable = !items.Any(entry => entry.IsArchiveMember);
            foreach (var command in physical) command.IsVisible = writable && (!items.Any(i => i.IsRemote) || command.Header is "Copy" or "Copy to other pane");
            diff.IsVisible = (folderTree ? FolderTreeDiffEntry() : GitDiffEntry(Files)) != null;
        };
        return new ContextMenu { ItemsSource = (MenuItem[]) [
            Command("Open", () => { if (Current() is { } entry) OpenEntry(entry, fromFolderTree: folderTree); }), diff,
            Command("Compare files", () => CompareFiles(false, Items())), AssistantCommand(Command(AskLabel, () => AskInRiverCode(Current()))),
            Command("Open containing folder", () => RevealInFolder(Current())),
            Command("Copy relative path and line   Ctrl+Shift+C", () => CopyEntryLocation(Current(), tab.Folder)),
            .. (fileLocks == null ? Array.Empty<MenuItem>() : [Command("Who is using this?", () => ShowEntryFileUsers(Items()))]), .. physical] };
    }

    void ShowFolderMenu(ListBox list, ContextRequestedEventArgs e, ContextMenu background, string folder, Action<string> update)
    {
        update(folder);
        var commands = background.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
        if (OperatingSystem.IsWindows() && !Sftp.IsRemote(folder) && !ArchiveLocation.IsArchiveLocation(folder) &&
            TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
        {
            if (!e.TryGetPosition(list, out var position)) position = new Point(18, 12);
            var point = list.PointToScreen(position);
            try
            {
                WindowsFileMenu.ApplyTheme(this);
                using var shell = WindowsFileMenu.CreateBackground(folder, handle.Handle, WindowsFileMenu.ShiftPressed());
                commands = shell.InsertAppCommands(commands);
                int id = shell.Choose(this, handle.Handle, point);
                if (id == 0) return;
                int index = WindowsFileMenu.AppCommandIndex(id);
                if (index < 0)
                {
                    shell.Invoke(id, handle.Handle, point);
                    if (list == OtherFiles && OtherReady) _ = RefreshOther();
                    return;
                }
                // TrackPopupMenuEx pumps messages. The pane can change folders while the menu is open.
                if (index < commands.Length && commands[index].IsEnabled &&
                    (list == OtherFiles ? otherFolder : tab.Folder) == folder)
                    commands[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Status.Text = $"Windows folder menu: {ex.Message}";
            }
        }
        background.Open(list);
    }
}
