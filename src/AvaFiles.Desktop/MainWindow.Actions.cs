using Microsoft.VisualBasic.FileIO;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    Entry[] Selected => Files.SelectedItems?.OfType<Entry>().DistinctBy(e => e.FullPath).ToArray() ?? [];

    void Shortcut(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (Picker.IsVisible) { PickerShortcut(e); return; }
        if (e.Key == Key.Escape && (primarySelectionRectangle.Cancel() || otherSelectionRectangle.Cancel()))
        { e.Handled = true; return; }
        if (e.Key == Key.Delete && ActiveFilters.IsKeyboardFocusWithin) return;
        if (e.Key == Key.L && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            bool other = OtherPane.IsKeyboardFocusWithin;
            if (other) { OtherAddress.Text = otherFolder; OtherFiles.Focus(); OtherBreadcrumbs.FocusParent(); }
            else { Address.Text = tab.Folder; Files.Focus(); Breadcrumbs.FocusParent(); }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (Breadcrumbs.IsKeyboardFocusWithin || OtherBreadcrumbs.IsKeyboardFocusWithin))
        {
            (OtherBreadcrumbs.IsKeyboardFocusWithin ? OtherFiles : Files).Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (Address.IsKeyboardFocusWithin || OtherAddress.IsKeyboardFocusWithin))
        {
            if (OtherAddress.IsKeyboardFocusWithin) { OtherAddress.Text = otherFolder; OtherFiles.Focus(); }
            else { Address.Text = tab.Folder; Files.Focus(); }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None &&
            typingList is { IsKeyboardFocusWithin: true } list && HasPrefix(list))
        {
            SelectByPrefix(list, " ");
            e.Handled = true;
            return;
        }
        if (OtherPane.IsKeyboardFocusWithin && HandleOtherShortcut(e)) return;
        bool detachedPreviewFocused = detachedGitPreview != null && Inspector.IsKeyboardFocusWithin;
        bool editing = detachedPreviewFocused || CodeView.IsKeyboardFocusWithin || e.Source is TextBox || (e.Source as Visual)?.GetVisualAncestors().OfType<TextBox>().Any() == true;
        Action? action = (e.Key, ctrl, e.KeyModifiers) switch
        {
            (Key.P, true, _) => ShowPicker,
            (Key.D, true, _) when !editing => () => OpenSelectedGitDiff(false),
            (Key.E, true, _) when !editing => OpenAtLine,
            (Key.C, _, KeyModifiers.Control | KeyModifiers.Shift) when !editing => CopyLocation,
            (Key.X, true, _) when !editing => () => Cut(this, new()),
            (Key.F, true, _) => () => { if (expanded) ToggleExpanded(this, new()); Query.Focus(); Query.SelectAll(); }
            ,
            (Key.F, _, KeyModifiers.Control | KeyModifiers.Shift) => () => { FilterToggle.IsChecked = FilterToggle.IsChecked != true; FilterToggleClick(this, new()); }
            ,
            (Key.Enter, true, _) when detachedPreviewFocused => () => OpenExternal(this, new()),
            (Key.Enter, true, _) when Files.SelectedItem != null => OpenSelected,
            (Key.Escape, _, _) when Query.IsKeyboardFocusWithin && (searching || searchDelay is { IsCancellationRequested: false }) => StopSearch,
            (Key.Escape, _, _) when !expanded && Inspector.IsKeyboardFocusWithin => LeavePreview,
            (Key.Escape, _, _) when !expanded && compactLayout && Inspector.IsVisible => () => { InspectorToggle.IsChecked = false; InspectorToggled(this, new()); FocusSelectedRow(); }
            ,
            (Key.Down, _, KeyModifiers.None) when compactLayout && Inspector.IsVisible && Files.IsKeyboardFocusWithin => () => StepPreview(1),
            (Key.Up, _, KeyModifiers.None) when compactLayout && Inspector.IsVisible && Files.IsKeyboardFocusWithin => () => StepPreview(-1),
            (Key.F6, _, _) when HasPreviewSelection => FocusPreview,
            (Key.F3, _, _) when results => () => NextMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1),
            (Key.F4, _, _) when HasPreviewSelection => () => ToggleExpanded(this, new()),
            (Key.G, true, _) when CodeView.IsVisible => GoToPreviewLine,
            (Key.Escape, _, _) when expanded => () => ToggleExpanded(this, new()),
            (Key.Space, _, KeyModifiers.None) when Files.IsKeyboardFocusWithin => () => { InspectorToggle.IsChecked = InspectorToggle.IsChecked != true; InspectorToggled(this, new()); }
            ,
            (Key.L, true, _) => () => { Address.Focus(); Address.SelectAll(); }
            ,
            (Key.T, true, _) => () => NewTab(this, new()),
            (Key.W, true, _) => () => CloseTab(tab),
            (Key.Left, _, KeyModifiers.Alt) => () => Back(this, new()),
            (Key.Right, _, KeyModifiers.Alt) => () => Forward(this, new()),
            (Key.Up, _, KeyModifiers.Alt) => () => Up(this, new()),
            (Key.F5, _, _) => () => Refresh(this, new()),
            (Key.Escape, _, _) when searching || searchDelay is { IsCancellationRequested: false } => StopSearch,
            (Key.Escape, _, _) when results => () => Refresh(this, new()),
            (Key.N, _, KeyModifiers.Control | KeyModifiers.Shift) => () => NewFolder(this, new()),
            (Key.C, true, _) when !editing => () => Copy(this, new()),
            (Key.V, true, _) when !editing => () => Paste(this, new()),
            (Key.F2, _, _) when !editing => () => Rename(this, new()),
            (Key.Delete, _, _) when !editing => () => Delete(this, new()),
            (Key.Enter, _, _) when Files.IsKeyboardFocusWithin => OpenSelected,
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
    }

    void NextMatch(int direction)
    {
        if (visibleHits.Count == 0) return;
        int index = Math.Clamp(Files.SelectedIndex + direction, 0, visibleHits.Count - 1);
        Files.SelectedIndex = index;
        Files.ScrollIntoView(visibleHits[index]);
        Files.Focus();
    }

    void SelectContextItem(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ListBox list || !e.GetCurrentPoint(list).Properties.IsRightButtonPressed) return;
        var row = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
        if (row?.DataContext is Entry entry && !row.IsSelected) list.SelectedItem = entry;
        if (row == null) list.SelectedItems?.Clear();
    }

    void ActivateItem(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) != null) OpenSelected();
    }

    async void OpenSelected()
    {
        if (Files.SelectedItem is not Entry entry) return;
        try
        {
            if (entry.Folder) await Browse(entry.FullPath);
            else if (entry.IsArchiveMember) OpenArchiveMemberPreview();
            else if (ArchiveLocation.IsZipFile(entry.FullPath)) await Browse(entry.FullPath);
            else Process.Start(new ProcessStartInfo(entry.FullPath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    async void Reveal(object? sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not Entry item) return;
        string parent = ArchiveAwareParent(item.FullPath);
        if (parent.Length > 0) await Browse(parent, select: item.FullPath);
    }

    void SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (detachedGitPreview != null) DismissDetachedGitPreview();
        else UpdateInspector();
    }

    void OtherSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (detachedGitPreview?.Source == OtherFiles) DismissDetachedGitPreview(close: true);
    }

    async Task<string?> Prompt(string title, string message, string? initial, string confirm)
    {
        var dialog = new Window { Title = title, Width = 430, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var input = new TextBox { Text = initial };
        if (initial != null) body.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = confirm, IsDefault = initial != null };
        cancel.Click += (_, _) => dialog.Close(null);
        ok.Click += (_, _) => dialog.Close(initial == null ? "yes" : input.Text);
        buttons.Children.Add(cancel); buttons.Children.Add(ok); body.Children.Add(buttons); dialog.Content = body;
        dialog.Opened += (_, _) => { if (initial != null) { input.Focus(); input.SelectAll(); } else cancel.Focus(); };
        return await dialog.ShowDialog<string?>(this);
    }

    async Task ChangeFiles(string label, Action operation)
    {
        if (busy) { Status.Text = "A file operation is already running."; return; }
        long version = viewVersion;
        busy = true;
        Status.Text = label;
        string? failure = null;
        try { await Task.Run(operation); }
        catch (Exception ex) { failure = ex.Message; }
        finally { busy = false; }
        if (version == viewVersion)
        {
            if (results) await Search(); else await Browse(tab.Folder);
        }
        if (failure != null) Status.Text = failure;
    }

    async void NewFolder(object? sender, RoutedEventArgs e)
    {
        string folder = tab.Folder;
        if (ArchiveDestinationBlocked(folder)) return;
        if (await Prompt("New folder", "Folder name", "New folder", "Create") is { } name)
            await ChangeFiles("Creating folder…", () => FileActions.CreateFolder(folder, name));
    }

    async void Rename(object? sender, RoutedEventArgs e)
    {
        if (Selected is not [var entry]) { Status.Text = "Select one item to rename."; return; }
        if (ArchiveActionsBlocked([entry])) return;
        if (await Prompt("Rename", "New name", entry.Name, "Rename") is not { } name || name == entry.Name) return;
        await ChangeFiles("Renaming…", () =>
        {
            string dest = FileActions.Child(Path.GetDirectoryName(entry.FullPath)!, name);
            if (entry.Folder) Directory.Move(entry.FullPath, dest); else File.Move(entry.FullPath, dest);
        });
    }

    async void Delete(object? sender, RoutedEventArgs e)
    {
        var items = Selected;
        if (ArchiveActionsBlocked(items)) return;
        if (items.Length == 0) { Status.Text = "Select an item to delete."; return; }
        string what = items.Length == 1 ? items[0].FullPath : $"{items.Length} selected items";
        bool recycle = OperatingSystem.IsWindows();
        string message = recycle ? $"Move {what} to the Recycle Bin?" : $"Permanently delete {what}? This includes all contents of selected folders.";
        if (await Prompt("Delete items", message, null, recycle ? "Move to Recycle Bin" : "Delete permanently") == null) return;
        await ChangeFiles("Deleting…", () =>
        {
            foreach (var path in FileActions.TopLevel(items.Select(item => item.FullPath)))
            {
                bool directory = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
                if (OperatingSystem.IsWindows())
                {
                    if (directory) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                    else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                }
                else if (directory) Directory.Delete(path, true);
                else File.Delete(path);
            }
        });
    }

    static readonly DataFormat<string> CutFormat = DataFormat.CreateStringApplicationFormat("avafiles-cut");
    static string? cutToken;
    static HashSet<string> pendingCut = [];
    void Copy(object? sender, RoutedEventArgs e) => PutFiles(Selected, false);
    void Cut(object? sender, RoutedEventArgs e) => PutFiles(Selected, true);

    async void PutFiles(Entry[] selected, bool cut)
    {
        if (ArchiveActionsBlocked(selected)) return;
        if (selected.Length == 0 || Clipboard == null) { Status.Text = "Select files or folders to copy."; return; }
        try
        {
            List<IStorageItem> items = [];
            foreach (var entry in selected)
            {
                IStorageItem? storage = entry.Folder ? await StorageProvider.TryGetFolderFromPathAsync(entry.FullPath) : await StorageProvider.TryGetFileFromPathAsync(entry.FullPath);
                if (storage == null) throw new IOException($"Could not access {entry.Name}.");
                items.Add(storage);
            }
            var transfer = new DataTransfer();
            string token = Guid.NewGuid().ToString("N");
            foreach (var storage in items)
            {
                var item = DataTransferItem.CreateFile(storage);
                if (cut) item.Set(CutFormat, token);
                transfer.Add(item);
            }
            await Clipboard.SetDataAsync(transfer);
            cutToken = cut ? token : null;
            pendingCut = cut ? FileActions.TopLevel(selected.Select(e => e.FullPath)).ToHashSet() : [];
            Status.Text = cut ? $"Cut {items.Count} items. Paste in the destination folder." : $"Copied {items.Count} items to the clipboard.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    bool PrimaryDestinationReady()
    {
        if (displayedTab == tab && (loading == null || results) && Address.Text == tab.Folder) return true;
        Status.Text = "Open the destination folder before transferring files.";
        return false;
    }

    void Paste(object? sender, RoutedEventArgs e)
    {
        if (PrimaryDestinationReady()) PasteInto(tab.Folder);
    }

    async void PasteInto(string folder)
    {
        if (ArchiveDestinationBlocked(folder)) return;
        try
        {
            using var data = await Clipboard!.TryGetDataAsync();
            var paths = (data == null ? null : await data.TryGetFilesAsync())?.Select(i => i.TryGetLocalPath() ?? throw new IOException("Only local files can be pasted.")).ToArray();
            if (paths == null || paths.Length == 0) { Status.Text = "The clipboard contains no files."; return; }
            string? marker = await data!.TryGetValueAsync(CutFormat);
            bool move = marker != null && marker == cutToken;
            var remaining = pendingCut;
            if (busy) { Status.Text = "A file operation is already running."; return; }
            var sources = FileActions.TopLevel(paths).Where(path => !move || remaining.Contains(path)).ToArray();
            if (sources.Length == 0) { Status.Text = "These items have already been moved."; return; }
            await ChangeFiles(move ? "Moving…" : "Copying…", () =>
            {
                foreach (var path in sources)
                {
                    FileActions.Transfer(path, folder, move);
                    if (move) remaining.Remove(path);
                }
            });
            await RefreshOther();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    async void Move(object? sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (ArchiveActionsBlocked(selected)) return;
        if (selected.Length == 0) { Status.Text = "Select items to move."; return; }
        try
        {
            var destination = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Move selected items to" })).FirstOrDefault()?.TryGetLocalPath();
            if (destination != null) await ChangeFiles("Moving…", () => { foreach (var path in FileActions.TopLevel(selected.Select(e => e.FullPath))) FileActions.Transfer(path, destination, true); });
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
