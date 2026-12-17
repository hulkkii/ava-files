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
    Entry[] Selected => Files.SelectedItems?.OfType<Entry>().Where(e => !e.IsHeading).DistinctBy(e => e.FullPath).ToArray() ?? [];

    void Shortcut(object? sender, KeyEventArgs e)
    {
        renameVersion++;
        if (renameEditor != null) return;
        bool ctrl = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (Picker.IsVisible) { PickerShortcut(e); return; }
        if (TerminalShortcut(e) || SuggestionKey(e)) return;
        if (e.Key == Key.S && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            e.Handled = true;
            ShowSftp(otherPaneActive);
            return;
        }
        if (ctrl && e.Key is Key.Z or Key.Y && (Files.IsKeyboardFocusWithin || OtherFiles.IsKeyboardFocusWithin || FolderContents.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            ReplayFiles(e.Key == Key.Y);
            return;
        }
        if (PinShortcut(e)) return;
        if (e.Key == Key.Escape && (primarySelectionRectangle.Cancel() || otherSelectionRectangle.Cancel()))
        { e.Handled = true; return; }
        if (e.Key == Key.Escape && TransferPanel.IsVisible && CancelTransfer()) { e.Handled = true; return; }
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
        bool treeFocused = FolderContents.IsKeyboardFocusWithin;
        if (treeFocused && HandleFolderTreeShortcut(e, ctrl)) return;
        bool detachedPreviewFocused = detachedGitPreview != null && Inspector.IsKeyboardFocusWithin;
        bool editing = detachedPreviewFocused || treeFocused || CodeView.IsKeyboardFocusWithin || MarkdownView.IsKeyboardFocusWithin || HtmlHost.IsKeyboardFocusWithin ||
            e.Source is TextBox or SelectableTextBlock || (e.Source as Visual)?.GetVisualAncestors().Any(ancestor => ancestor is TextBox or SelectableTextBlock) == true;
        // Enter and Space on a focused group heading toggle the group instead of opening or previewing a file.
        if (e.Key is Key.Enter or Key.Space && e.KeyModifiers == KeyModifiers.None && e.Source is Button { Classes: var classes } && classes.Contains("section-heading")) return;
        Action? action = (e.Key, ctrl, e.KeyModifiers) switch
        {
            (Key.P, true, _) => ShowPicker,
            (Key.P, _, _) when IsCommandsShortcut(e) => ShowCommands,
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
            (Key.Escape, _, _) when Query.IsKeyboardFocusWithin && !string.IsNullOrEmpty(Query.Text) => () => ClearSearch(this, new()),
            (Key.Escape, _, _) when !expanded && Inspector.IsKeyboardFocusWithin => LeavePreview,
            (Key.Escape, _, _) when !expanded && compactLayout && Inspector.IsVisible => DismissCompactPreview,
            (Key.Down, _, KeyModifiers.None) when compactLayout && Inspector.IsVisible && Files.IsKeyboardFocusWithin => () => StepPreview(1),
            (Key.Up, _, KeyModifiers.None) when compactLayout && Inspector.IsVisible && Files.IsKeyboardFocusWithin => () => StepPreview(-1),
            (Key.F6, _, _) when Inspector.IsVisible && HasPreviewSelection => FocusPreview,
            (Key.F3, _, _) when results => () => NextMatch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1),
            (Key.F4, _, _) when Inspector.IsVisible && HasPreviewSelection => () => ToggleExpanded(this, new()),
            (Key.G, true, _) when CodeView.IsVisible => GoToPreviewLine,
            (Key.Escape, _, _) when expanded => () => ToggleExpanded(this, new()),
            (Key.Space, _, KeyModifiers.None) when Files.IsKeyboardFocusWithin => TogglePreview,
            (Key.L, true, _) => () => { Address.Focus(); Address.SelectAll(); }
            ,
            (Key.T, true, _) => () => NewTab(this, new()),
            (Key.W, true, _) => () => CloseTab(tab),
            (Key.Back, _, KeyModifiers.None) when Files.IsKeyboardFocusWithin => () => Back(this, new()),
            (Key.Left, _, KeyModifiers.Alt) => () => Back(this, new()),
            (Key.Right, _, KeyModifiers.Alt) => () => Forward(this, new()),
            (Key.Up, _, KeyModifiers.Alt) => () => Up(this, new()),
            (Key.F5, _, _) => () => Refresh(this, new()),
            (Key.Escape, _, _) when searching || searchDelay is { IsCancellationRequested: false } => StopSearch,
            (Key.Escape, _, _) when pendingCut.Count > 0 && !editing => CancelCut,
            (Key.Escape, _, _) when results => () => Refresh(this, new()),
            (Key.N, _, KeyModifiers.Control | KeyModifiers.Shift) => () => NewFolder(this, new()),
            (Key.N, _, KeyModifiers.Control or KeyModifiers.Meta) => NewWindow,
            (Key.C, true, _) when !editing => () => Copy(this, new()),
            (Key.V, true, _) when !editing => () => Paste(this, new()),
            (Key.F2, _, _) when !editing => () => Rename(this, new()),
            (Key.Delete, _, _) when !editing => () => DeleteItems(ActionSelection, permanent: e.KeyModifiers.HasFlag(KeyModifiers.Shift)),
            (Key.Enter, _, _) when Files.IsKeyboardFocusWithin => OpenSelected,
            _ => null
        };
        if (action != null) { e.Handled = true; action(); }
    }

    void NextMatch(int direction)
    {
        if (visibleHits.Count == 0) return;
        int index = Math.Clamp(Files.SelectedIndex + direction, 0, visibleHits.Count - 1);
        // Step over File names and Contents headings; at the edge of the list, take the nearest match the other way.
        int step = direction;
        while (visibleHits[index].IsHeading)
        {
            if (index + step < 0 || index + step >= visibleHits.Count)
            {
                if (step != direction) return;
                step = -direction;
                continue;
            }
            index += step;
        }
        Files.SelectedIndex = index;
        Files.ScrollIntoView(visibleHits[index]);
        Files.Focus();
    }

    // Mouse back and forward buttons navigate the pane under the pointer.
    void MouseNavigate(object? sender, PointerPressedEventArgs e)
    {
        renameVersion++;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed) || Picker.IsVisible) return;
        e.Handled = true;
        bool back = kind == PointerUpdateKind.XButton1Pressed;
        if (OtherPane.IsVisible && e.Source is Visual source && (source == OtherPane || OtherPane.IsVisualAncestorOf(source)))
        { if (back) OtherBack(); else OtherForward(); }
        else if (back) Back(this, new());
        else Forward(this, new());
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
        if (renameEditor == null && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true) != null) OpenSelected();
    }

    /// <summary>Opens a file with its default app. Checks replace it so they never launch real apps.</summary>
    internal static Action<string> ShellOpen { get; set; } =
        path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    void OpenSelected()
    {
        if (Files.SelectedItem is Entry entry) OpenEntry(entry);
    }

    async void OpenEntry(Entry entry, bool fromFolderTree = false)
    {
        try
        {
            if (entry.Folder) await Browse(entry.FullPath);
            else if (entry.IsRemote) ShowRemotePreview(entry);
            else if (entry.IsArchiveMember)
            {
                if (fromFolderTree) await Browse(ArchiveAwareParent(entry.FullPath), select: entry.FullPath);
                if ((Files.SelectedItem as Entry)?.FullPath == entry.FullPath) OpenArchiveMemberPreview();
            }
            else if (ArchiveLocation.IsZipFile(entry.FullPath)) await Browse(entry.FullPath);
            else ShellOpen(entry.FullPath);
        }
        catch (Exception ex) { Status.Text = ex.Message; OfferFileUsers(ex, [entry.FullPath]); }
    }

    void Reveal(object? sender, RoutedEventArgs e) => RevealInFolder(Files.SelectedItem as Entry);

    async void RevealInFolder(Entry? item)
    {
        if (item == null) return;
        string parent = ArchiveAwareParent(item.FullPath);
        if (parent.Length > 0) await Browse(parent, select: item.FullPath);
    }

    void SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DropHeadings(Files, e)) return;
        if (restoringFolderSelection) return;
        if (detachedGitPreview != null) DismissDetachedGitPreview();
        else UpdateInspector();
    }

    void OtherSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DropHeadings(OtherFiles, e)) return;
        if (otherPaneActive) UpdateSelectionActions();
        if (detachedGitPreview?.Source == OtherFiles || Sftp.IsRemote(explicitPreviewPath)) DismissExplicitPreview();
    }

    async Task<string?> Prompt(string title, string message, string? initial, string confirm, bool confirmByDefault = false)
    {
        var dialog = new Window { Title = title, Width = 430, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        body.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var input = new TextBox { Text = initial };
        if (initial != null) body.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var ok = new Button { Content = confirm, IsDefault = initial != null || confirmByDefault };
        cancel.Click += (_, _) => dialog.Close(null);
        ok.Click += (_, _) => dialog.Close(initial == null ? "yes" : input.Text);
        buttons.Children.Add(cancel); buttons.Children.Add(ok); body.Children.Add(buttons); dialog.Content = body;
        dialog.Opened += (_, _) =>
        {
            if (initial != null)
            {
                input.Focus();
                input.SelectAll();
            }
            else if (confirmByDefault) ok.Focus(NavigationMethod.Tab);
            else cancel.Focus();
        };
        return await dialog.ShowDialog<string?>(this);
    }

    /// <param name="involved">The files the operation touches, checked when it fails because one is in use. By default the primary selection as it was at the start.</param>
    async Task<bool> ChangeFiles(string label, Func<Task> operation, IEnumerable<string>? involved = null, bool replay = false)
    {
        if (busy) { Status.Text = "A file operation is already running."; return false; }
        string[] inUseCandidates = involved?.ToArray() ?? DiskPaths(Selected);
        long version = viewVersion;
        busy = true;
        Status.Text = label;
        string? failure = null;
        Exception? error = null;
        try
        {
            await operation();
            if (!replay) redoFiles.Clear();
        }
        catch (Exception ex) { failure = ex.Message; error = ex; }
        finally { busy = false; }
        if (version == viewVersion)
        {
            if (results) await Search(); else await Browse(tab.Folder);
        }
        await RefreshOther();
        if (failure != null) Status.Text = failure;
        if (error != null) OfferFileUsers(error, inUseCandidates);
        return failure == null;
    }

    enum PasteChoice { Cancel, Skip, Replace }
    sealed record PasteConflict(string Target, string? BlockedReason);

    Task<(PasteChoice Choice, bool ApplyToAll)> PromptPasteConflict(PasteConflict conflict)
    {
        var dialog = new Window
        {
            Title = "Paste conflict", Width = 440, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = $"An item named “{Path.GetFileName(conflict.Target)}” already exists.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        body.Children.Add(new TextBlock
        {
            Text = Path.GetDirectoryName(conflict.Target), Classes = { "muted" },
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        if (conflict.BlockedReason is { } reason)
            body.Children.Add(new TextBlock { Text = reason, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var applyToAll = new CheckBox { Content = "Apply to all" };
        ToolTip.SetTip(applyToAll, "Use this choice for the remaining conflicts in this paste.");
        body.Children.Add(applyToAll);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var skip = new Button { Content = "Skip", IsDefault = true };
        cancel.Click += (_, _) => dialog.Close((PasteChoice.Cancel, false));
        skip.Click += (_, _) => dialog.Close((PasteChoice.Skip, applyToAll.IsChecked == true));
        buttons.Children.Add(cancel);
        if (conflict.BlockedReason == null)
        {
            var replace = new Button { Content = "Replace" };
            replace.Click += (_, _) => dialog.Close((PasteChoice.Replace, applyToAll.IsChecked == true));
            buttons.Children.Add(replace);
        }
        buttons.Children.Add(skip);
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.Opened += (_, _) => skip.Focus();
        return dialog.ShowDialog<(PasteChoice, bool)>(this);
    }

    void NewFolder(object? sender, RoutedEventArgs e)
    {
        if (!otherPaneActive) NewFolderIn(tab.Folder);
        else if (OtherReady) NewFolderIn(otherFolder!);
    }

    async void NewFolderIn(string folder)
    {
        if (ArchiveDestinationBlocked(folder)) return;
        if (await Prompt("New folder", "Folder name", "New folder", "Create") is not { } name) return;
        if (Sftp.IsRemote(folder))
            await ChangeFiles("Creating remote folder…", async () =>
            {
                var parent = Sftp.Parse(folder);
                var path = parent.FolderChild(name);
                var client = await ConnectSftp(parent.Host, peerLifetime.Token);
                await client.CreateNewDirectoryAsync(path, cancellationToken: peerLifetime.Token);
            }, []);
        else await ChangeFiles("Creating folder…", async () =>
        {
            await Task.Run(() => FileActions.CreateFolder(folder, name));
            await Remember(EditKind.NewFolder, [("", FileActions.Child(folder, name))]);
        });
    }

    void Rename(object? sender, RoutedEventArgs e) => RenameEntries(ActionSelection, otherPaneActive ? OtherFiles : folderTreeActive ? null : Files);

    async void RenameEntries(Entry[] items, ListBox? list = null)
    {
        if (items is not [var entry]) { Status.Text = "Select one item to rename."; return; }
        if (!RemoteFolders(items) && ArchiveActionsBlocked(items)) return;
        if (list != null && (list != Files || !results) && StartRename(list, entry)) return;
        if (await Prompt("Rename", "New name", entry.Name, "Rename") is not { } name || name == entry.Name) return;
        await RenameEntry(entry, name);
    }

    async Task RenameEntry(Entry entry, string name, ListBox? list = null)
    {
        string? dest = null;
        bool renamed;
        if (entry.IsRemote)
            renamed = await ChangeFiles("Renaming remote folder…", async () =>
            {
                var source = Sftp.Parse(entry.FullPath);
                var parent = Sftp.Parse(source.Parent);
                string target = parent.FolderChild(name);
                var client = await RemoteDirectory(source);
                if (await client.GetAttributesAsync(target, followLinks: false, filter: null, cancellationToken: peerLifetime.Token) != null)
                    throw new IOException($"{name} already exists on the host.");
                await client.RenameAsync(source.Path, target, peerLifetime.Token);
                dest = new Sftp(source.Host, target).ToString();
            }, []);
        else renamed = await ChangeFiles("Renaming…", async () =>
        {
            dest = FileActions.Child(Path.GetDirectoryName(entry.FullPath)!, name);
            await Task.Run(() =>
            {
                if (entry.Folder) Directory.Move(entry.FullPath, dest); else File.Move(entry.FullPath, dest);
            });
            await Remember(EditKind.Rename, [(entry.FullPath, dest)]);
        }, [entry.FullPath]);
        if (renamed && list != null && list.IsKeyboardFocusWithin && list.SelectedItem == null && dest != null)
        {
            list.SelectedItem = RevealEntry(list, dest);
            if (list.SelectedItem != null) FocusSelectedRow(list);
        }
    }

    void Delete(object? sender, RoutedEventArgs e) => DeleteItems(ActionSelection, permanent: false);

    /// <summary>
    /// Deletes a selection. On Windows, Delete moves items to the Recycle Bin and Shift+Delete deletes them permanently,
    /// as in Explorer. Other systems always delete permanently.
    /// </summary>
    async void DeleteItems(Entry[] items, bool permanent)
    {
        if (RemoteFolders(items))
        {
            var folders = items.Select(i => Sftp.Parse(i.FullPath)).ToArray();
            string target = folders.Length == 1 ? folders[0].Path : $"{folders.Length} selected folders in {Sftp.Parse(folders[0].Parent).Path}";
            if (await Prompt("Delete remote folders", $"Permanently delete {target} on {folders[0].Host}, including all contents? This cannot be undone.",
                null, "Delete permanently") == null) return;
            await ChangeFiles("Deleting remote folders…", async () =>
            {
                foreach (var folder in folders)
                {
                    var client = await RemoteDirectory(folder);
                    await client.DeleteDirectoryAsync(folder.Path, recursive: true, cancellationToken: peerLifetime.Token);
                }
            }, []);
            return;
        }
        if (ArchiveActionsBlocked(items)) return;
        if (items.Length == 0) { Status.Text = "Select an item to delete."; return; }
        string what = items.Length == 1 ? items[0].FullPath : $"{items.Length} selected items";
        bool recycle = OperatingSystem.IsWindows() && !permanent;
        string message = recycle ? $"Move {what} to the Recycle Bin?"
            : $"Permanently delete {what}? This can't be undone, and it includes all contents of selected folders.";
        if (await Prompt(recycle ? "Delete items" : "Delete permanently", message, null,
            recycle ? "Move to Recycle Bin" : "Delete permanently", confirmByDefault: true) == null) return;
        var paths = FileActions.TopLevel(items.Select(item => item.FullPath));
        bool aborted = false;
        nint owner = TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? handle.Handle : 0;
        bool completed = await ChangeFiles("Deleting…", async () =>
        {
            // The Windows engine asks before deleting an item it can't recycle, such as one on a network drive.
            if (OperatingSystem.IsWindows()) aborted = await WindowsFileOperation.DeleteAsync(paths, !recycle, owner);
            else await Task.Run(() =>
            {
                foreach (var path in paths)
                    if (File.GetAttributes(path).HasFlag(FileAttributes.Directory)) Directory.Delete(path, true);
                    else File.Delete(path);
            });
        }, paths);
        if (completed && !aborted) undoFiles.Clear();
        if (completed && aborted) Status.Text = "Delete canceled.";
    }

    static readonly DataFormat<string> CutFormat = DataFormat.CreateStringApplicationFormat("avafiles-cut");
    static readonly StringComparer clipboardPathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    static string? cutToken;
    static HashSet<string> pendingCut = [];
    void Copy(object? sender, RoutedEventArgs e) => PutFiles(ActionSelection, false);
    void Cut(object? sender, RoutedEventArgs e) => PutFiles(ActionSelection, true);

    async void PutFiles(Entry[] selected, bool cut)
    {
        if (!cut && selected.Any(i => i.IsRemote) && Clipboard is { } remote)
        {
            try
            {
                await remote.SetDataAsync(RemoteTransfer(selected, false));
                ClearCut();
                UpdatePasteState();
                Status.Text = "Paste in a local Ava Files folder.";
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            return;
        }
        if (ArchiveActionsBlocked(selected)) return;
        if (selected.Length == 0 || Clipboard is not { } clipboard) { Status.Text = "Select files or folders to copy."; return; }
        try
        {
            string[] paths = cut ? FileActions.TopLevel(selected.Select(e => e.FullPath)) : selected.Select(e => e.FullPath).ToArray();
            string? token = cut ? Guid.NewGuid().ToString("N") : null;
            await WriteClipboardFiles(clipboard, paths, token);
            cutToken = token;
            pendingCut = cut ? paths.ToHashSet(clipboardPathComparer) : [];
            RefreshCutMarks();
            Status.Text = cut ? $"Cut {paths.Length} items. Paste in the destination folder." : $"Copied {paths.Length} items to the clipboard.";
            UpdatePasteState();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    async Task WriteClipboardFiles(IClipboard clipboard, IEnumerable<string> paths, string? token, string? replaceToken = null)
    {
        var transfer = new DataTransfer();
        foreach (var path in paths)
        {
            var storage = Directory.Exists(path) ? (IStorageItem?)await StorageProvider.TryGetFolderFromPathAsync(path) : await StorageProvider.TryGetFileFromPathAsync(path);
            if (storage == null) throw new IOException($"Could not access {Path.GetFileName(path)}.");
            var item = DataTransferItem.CreateFile(storage);
            if (token != null) item.Set(CutFormat, token);
            transfer.Add(item);
        }
        if (replaceToken != null)
        {
            using var current = await clipboard.TryGetDataAsync();
            if (current == null || await current.TryGetValueAsync(CutFormat) != replaceToken) return;
        }
        if (transfer.Items.Count == 0) await clipboard.ClearAsync();
        else await clipboard.SetDataAsync(transfer);
    }

    bool PrimaryDestinationReady()
    {
        if (displayedTab == tab && (loading == null || results) && Address.Text == tab.Folder) return true;
        Status.Text = "Open the destination folder before transferring files.";
        return false;
    }

    int pasteProbe;

    async void CancelCut()
    {
        if (cutToken is not { } token || Clipboard is not { } clipboard) return;
        try
        {
            await WriteClipboardFiles(clipboard, pendingCut.ToArray(), token: null, replaceToken: token);
            if (cutToken == token) ClearCut();
            UpdatePasteState();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void ClearCut()
    {
        cutToken = null;
        pendingCut = [];
        RefreshCutMarks();
    }

    /// <summary>Dims the rows of cut items in every window and clears the dimming of the rest.</summary>
    void RefreshCutMarks()
    {
        Entry.CutPaths = pendingCut.ToHashSet(clipboardPathComparer);
        var windows = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.Windows.OfType<MainWindow>().ToList() ?? [];
        if (!windows.Contains(this)) windows.Add(this);
        foreach (var window in windows)
            foreach (var entry in ListingEntries(window.Files).Concat(window.rows).Concat(ListingEntries(window.OtherFiles))
                .Concat(FolderTreeEntries(window.FolderContents.Items)))
                entry.RefreshCut();
    }

    /// <summary>
    /// Enables Paste when the clipboard offers files. The clipboard is checked when the window activates,
    /// after writing to it, and when the pointer reaches the command bar.
    /// </summary>
    async void UpdatePasteState()
    {
        int probe = ++pasteProbe;
        bool files;
        try
        {
            var formats = Clipboard is { } clipboard ? await clipboard.GetDataFormatsAsync() : [];
            files = formats.Contains(DataFormat.File) || formats.Contains(RemoteFormat);
        }
        catch (Exception) { files = true; } // Another app can hold the clipboard open. Leave Paste available.
        if (probe != pasteProbe) return;
        PasteButton.IsEnabled = files;
        if (pendingCut.Count > 0 && !files) ClearCut();
        else if (pendingCut.Count > 0 && cutToken != null && Clipboard is { } current)
        {
            // Another app replaced the clipboard: the cut is over, so the rows are no longer dimmed.
            try
            {
                using var data = await current.TryGetDataAsync();
                string? marker = data == null ? null : await data.TryGetValueAsync(CutFormat);
                if (probe == pasteProbe && marker != cutToken) ClearCut();
            }
            catch (Exception) { }
        }
        ToolTip.SetTip(PasteButton, files ? "Paste files (Ctrl+V)" : "Paste files (Ctrl+V) · The clipboard has no files");
    }

    void CommandBarEntered(object? sender, PointerEventArgs e) => UpdatePasteState();

    void Paste(object? sender, RoutedEventArgs e)
    {
        if (otherPaneActive) { if (OtherReady) PasteInto(otherFolder!); }
        else if (PrimaryDestinationReady()) PasteInto(tab.Folder);
    }

    async void PasteInto(string folder)
    {
        if (ArchiveDestinationBlocked(folder)) return;
        if (Clipboard is not { } clipboard) { Status.Text = "Clipboard unavailable."; return; }
        bool refocusOther = OtherFiles.IsKeyboardFocusWithin;
        uint clipboardSequence = OperatingSystem.IsWindows() && TryGetPlatformHandle()?.HandleDescriptor == "HWND"
            ? WindowsClipboardFiles.SequenceNumber() : 0;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data != null && remoteClipboard is { } remote && await data.TryGetValueAsync(RemoteFormat) == remote.Id)
            {
                await CopySftp(remote.Paths, folder, false);
                return;
            }
            if (data == null || await data.TryGetFilesAsync() is not { Length: > 0 } items)
            { Status.Text = "The clipboard contains no files."; return; }
            try
            {
                List<(string? Source, IStorageFile? File, string Target)> transfers = [];
                foreach (var item in items)
                {
                    if (item.TryGetLocalPath() is { } path && Path.IsPathFullyQualified(path))
                    {
                        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                        transfers.Add((path, null, FileActions.Child(folder, Path.GetFileName(path))));
                    }
                    else if (item is IStorageFile file) transfers.Add((null, file, FileActions.Child(folder, file.Name)));
                    else throw new IOException("This clipboard folder has no filesystem path. Copy it to a folder in Explorer first.");
                }
                string? marker = await data.TryGetValueAsync(CutFormat);
                bool avaCut = Guid.TryParseExact(marker, "N", out _);
                bool move = transfers.All(transfer => transfer.Source != null) &&
                    (avaCut || OperatingSystem.IsWindows() && await WindowsClipboardFiles.IsCutAsync(data));
                if (Sftp.IsRemote(folder))
                {
                    await CopySftp(transfers.Select(t => t.Source ?? throw new IOException("Choose local files first.")).ToArray(), folder, move);
                    return;
                }
                if (busy) { Status.Text = "A file operation is already running."; return; }
                var sources = FileActions.TopLevel(transfers.Select(transfer => transfer.Source).OfType<string>())
                    .Where(path => !move || !avaCut || marker != cutToken || pendingCut.Contains(path))
                    .ToHashSet(clipboardPathComparer);
                if (move && sources.Count == 0) { Status.Text = "These items have already been moved."; return; }
                var remaining = new HashSet<string>(sources, clipboardPathComparer);
                int count = remaining.Count;
                await TransferInto(folder, transfers, sources, move, refocusOther, "Paste", done: null, moved: source => remaining.Remove(source));
                if (move && avaCut && remaining.Count != count)
                {
                    if (marker == cutToken)
                    {
                        pendingCut.IntersectWith(remaining);
                        RefreshCutMarks();
                    }
                    await WriteClipboardFiles(clipboard, remaining, marker, replaceToken: marker);
                    UpdatePasteState();
                }
                else if (move && remaining.Count == 0 && clipboardSequence != 0 && OperatingSystem.IsWindows())
                {
                    WindowsClipboardFiles.ClearIfCurrent(clipboardSequence);
                    UpdatePasteState();
                }
            }
            finally
            {
                foreach (var item in items) item.Dispose();
            }
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void Move(object? sender, RoutedEventArgs e) => MoveEntries(ActionSelection);

    async void MoveEntries(Entry[] selected)
    {
        if (ArchiveActionsBlocked(selected)) return;
        if (selected.Length == 0) { Status.Text = "Select items to move."; return; }
        try
        {
            var destination = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Move selected items to" })).FirstOrDefault()?.TryGetLocalPath();
            if (destination != null) await TransferPaths(selected.Select(e => e.FullPath), destination, true, false, "Move");
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
