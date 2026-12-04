using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    const int FolderPreviewItems = 200;
    Entry? folderPreviewEntry;
    CancellationTokenSource? folderTreeReads;
    bool restoringFolderSelection, folderTreeActive;

    bool HasFolderTree => FolderPreview.IsVisible && FolderContents.ItemCount > 0;
    // Keep a cached branch on screen during refresh. Its descendants become actionable after the read succeeds.
    bool IsAvailableFolderNode(TreeViewItem node) => HasFolderTree && node.IsEffectivelyVisible &&
        node.Header is Entry && FolderContents.IsVisualAncestorOf(node) &&
        node.GetVisualAncestors().OfType<TreeViewItem>().All(parent => parent.IsExpanded &&
            parent.Tag is FolderBranchRead { Ready: true } read && read.Scope == folderTreeReads);
    TreeViewItem? SelectedFolderNode => FolderContents.SelectedItem is TreeViewItem node && IsAvailableFolderNode(node)
        ? node : FolderContents.SelectedItems.OfType<TreeViewItem>().FirstOrDefault(IsAvailableFolderNode);
    Entry? CurrentFolderTreeEntry => SelectedFolderNode?.Header as Entry;
    Entry[] FolderTreeSelection => FolderContents.SelectedItems.OfType<TreeViewItem>()
        .Where(IsAvailableFolderNode).Select(node => node.Header).OfType<Entry>().ToArray();

    const int ReadmeLimit = 32 * 1024;
    static readonly string[] ReadmeNames = ["README.md", "README.markdown", "README.txt", "README.rst", "README"];

    sealed record FolderListing(int Folders, int Files, long Bytes, IReadOnlyList<Entry> Shown,
        string? ReadmeName = null, string? ReadmeText = null, bool ReadmeTruncated = false);

    /// <summary>
    /// Previews a folder, or the top level of a ZIP file, as a summary and its first entries. Reading runs off the
    /// UI thread and stops when the selection changes, so large or network folders do not hold up arrow-key browsing.
    /// </summary>
    async Task LoadFolderPreview(Entry folder, int version)
    {
        bool zip = !folder.Folder;
        string path = zip ? new ArchiveLocation(folder.FullPath, "").ToString() : folder.FullPath;
        if (!FolderPreview.IsVisible) PreviewText.Text = zip ? "Reading ZIP…" : "Reading folder…";
        bool hidden = Hidden.IsChecked == true;
        using var request = new CancellationTokenSource();
        previewRequest = request;
        try
        {
            var summary = await Task.Run(() => ReadFolderListing(path, hidden, request.Token), request.Token);
            if (version != previewVersion) return;
            ShowFolderListing(folder, summary);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (version != previewVersion) return;
            ClearFolderTree();
            UpdateSelectionActions();
            FolderPreview.IsVisible = false;
            PreviewText.IsVisible = true;
            PreviewText.Text = ex.Message;
        }
        finally { if (previewRequest == request) previewRequest = null; }
    }

    static FolderListing ReadFolderListing(string path, bool hidden, CancellationToken token)
    {
        var children = ReadFolderChildren(path, hidden, token);
        int folders = children.Count(entry => entry.Folder);
        long bytes = children.Where(entry => !entry.Folder).Sum(entry => Math.Max(entry.Bytes, 0));
        var shown = PreviewChildren(children);
        var listing = new FolderListing(folders, children.Count - folders, bytes, shown);
        var readme = ReadmeNames.Select(name => children.FirstOrDefault(entry => !entry.Folder &&
            entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(entry => entry != null);
        if (readme == null) return listing;
        token.ThrowIfCancellationRequested();
        try
        {
            var (text, truncated, _) = readme.IsArchiveMember ? ReadArchiveTextPreview(readme.FullPath, token) : ReadReadme(readme.FullPath);
            if (text == null) return listing;
            if (text.Length > ReadmeLimit) { text = text[..ReadmeLimit]; truncated = true; }
            return listing with { ReadmeName = readme.Name, ReadmeText = text.TrimEnd(), ReadmeTruncated = truncated };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return listing; }
    }

    static List<Entry> ReadFolderChildren(string path, bool hidden, CancellationToken token) =>
        ArchiveLocation.IsArchiveLocation(path) ? ReadArchiveFolder(path, hidden, token) : ReadPhysicalFolder(path, hidden, token);

    static Entry[] PreviewChildren(IEnumerable<Entry> children) => children.OrderByDescending(entry => entry.Folder)
        .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).Take(FolderPreviewItems).ToArray();

    static (string? Text, bool Truncated, string Format) ReadReadme(string path)
    {
        using var stream = OpenPreview(path);
        int size = (int)Math.Min(ReadmeLimit, stream.Length);
        byte[] bytes = new byte[size];
        int count = stream.ReadAtLeast(bytes, size, false);
        return DecodePreviewText(bytes, count, stream.Length > count);
    }

    void ShowFolderListing(Entry folder, FolderListing summary)
    {
        static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";
        int total = summary.Folders + summary.Files;
        FolderSummary.Text = total == 0 ? (folder.Folder ? "Empty folder" : "Empty ZIP") : string.Join(" · ",
            new[] { summary.Folders > 0 ? Count(summary.Folders, "folder") : "", summary.Files > 0 ? Count(summary.Files, "file") : "" }
            .Where(part => part.Length > 0));
        var details = new List<string>();
        if (summary.Files > 0) details.Add($"{Entry.FormatBytes(summary.Bytes)} {(folder.Folder ? "in files" : "uncompressed")}");
        if (folder.Modified.Length > 0) details.Add($"Modified {folder.Modified}");
        FolderDetail.Text = string.Join(" · ", details);
        FolderDetail.IsVisible = details.Count > 0;
        bool newRoot = folderPreviewEntry == null;
        CancelFolderTreeReads();
        folderTreeReads = new();
        SyncFolderNodes(FolderContents, summary.Shown);
        FolderContents.IsVisible = summary.Shown.Count > 0;
        FolderMore.IsVisible = total > summary.Shown.Count;
        FolderMore.Text = $"Showing {summary.Shown.Count:N0} of {total:N0} items. Open it to see all of them.";
        ReadmeSection.IsVisible = summary.ReadmeText != null;
        ReadmeName.Text = summary.ReadmeName + (summary.ReadmeTruncated ? " · first 32 KiB" : "");
        ReadmeText.Text = summary.ReadmeText;
        folderPreviewEntry = folder;
        UpdateFolderGit();
        if (newRoot) FolderPreview.Offset = default;
        FolderPreview.IsVisible = true;
        PreviewText.IsVisible = false;
        if (folderTreeActive) UpdateSelectionActions();
        RefreshExpandedFolders(FolderContents.Items);
    }

    void ClearFolderTree()
    {
        if (folderPreviewEntry == null) return;
        folderTreeActive = false;
        CancelFolderTreeReads();
        FolderContents.ContextMenu?.Close();
        FolderContents.SelectedItems.Clear();
        FolderContents.Items.Clear();
        folderPreviewEntry = null;
    }

    void CancelFolderTreeReads()
    {
        folderTreeReads?.Cancel();
        folderTreeReads?.Dispose();
        folderTreeReads = null;
    }

    static TreeViewItem FolderMessage(string text) => new() { Header = text, IsEnabled = false, Focusable = false };

    void SyncFolderNodes(ItemsControl owner, IReadOnlyList<Entry> entries)
    {
        // Keep the existing containers so selection, focus and expansion survive a refresh.
        var items = owner.Items;
        bool hadFocus = owner.IsKeyboardFocusWithin;
        var keys = entries.Select(entry => (entry.FullPath, entry.Folder)).ToHashSet();
        var existing = new Dictionary<(string, bool), TreeViewItem>();
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is TreeViewItem { Header: Entry entry } node && keys.Contains((entry.FullPath, entry.Folder)))
                existing.Add((entry.FullPath, entry.Folder), node);
            else items.RemoveAt(i);
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!existing.TryGetValue((entry.FullPath, entry.Folder), out var node))
            {
                node = new TreeViewItem { Header = entry };
                node.Classes.Add("folder-tree-row");
                AutomationProperties.SetName(node, entry.Name);
                if (entry.Folder) node.Items.Add(FolderMessage("Loading folder…"));
                else node.Classes.Add("file");
            }
            else if (!Equals(node.Header, entry)) node.Header = entry;
            if (i < items.Count && ReferenceEquals(items[i], node)) continue;
            items.Remove(node);
            items.Insert(i, node);
        }
        if (hadFocus && !owner.IsKeyboardFocusWithin)
        {
            if (owner is TreeViewItem parent)
            {
                FolderContents.SelectedItem = parent;
                parent.Focus();
            }
            else FocusFolderTree();
        }
    }

    void RefreshExpandedFolders(ItemCollection items)
    {
        foreach (var node in items.OfType<TreeViewItem>().Where(node => node.IsExpanded).ToArray())
            _ = LoadFolderBranch(node);
    }

    sealed record FolderBranchRead(CancellationTokenSource Scope)
    {
        internal bool Ready { get; set; }
    }

    async Task LoadFolderBranch(TreeViewItem node)
    {
        if (!IsAvailableFolderNode(node) || folderTreeReads is not { } read || (node.Tag is FolderBranchRead previous && previous.Scope == read) ||
            node.Header is not Entry { Folder: true } folder) return;
        var current = new FolderBranchRead(read);
        node.Tag = current;
        var token = read.Token;
        bool StillCurrent() => !token.IsCancellationRequested && ReferenceEquals(node.Tag, current) && IsAvailableFolderNode(node);
        bool hidden = Hidden.IsChecked == true;
        try
        {
            var (shown, count) = await Task.Run(() =>
            {
                if (!folder.IsArchiveMember && File.GetAttributes(folder.FullPath).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Open this folder to follow its link.");
                var children = ReadFolderChildren(folder.FullPath, hidden, token);
                return (PreviewChildren(children), children.Count);
            }, token);
            if (!StillCurrent()) return;
            current.Ready = true;
            SyncFolderNodes(node, shown);
            if (count == 0) node.Items.Add(FolderMessage("Empty folder"));
            else if (count > shown.Length) node.Items.Add(FolderMessage($"Showing {shown.Length:N0} of {count:N0} items"));
            if (folderTreeActive) UpdateSelectionActions();
            if (node.IsExpanded) RefreshExpandedFolders(node.Items);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!StillCurrent()) return;
            node.Items.Clear();
            node.Items.Add(FolderMessage(ex.Message));
            node.Tag = null;
            if (folderTreeActive) UpdateSelectionActions();
        }
    }

    void InitializeFolderTree()
    {
        FolderContents.GotFocus += (_, _) => SetActivePane(false, folderTree: true);
        FolderContents.SelectionChanged += (_, _) => { if (folderTreeActive) UpdateSelectionActions(); };
        FolderContents.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(true)?.Header is Entry)
                SetActivePane(false, folderTree: true);
        }, RoutingStrategies.Tunnel);
        FolderContents.AddHandler(TreeViewItem.ExpandedEvent, (_, e) =>
        {
            if (e.Source is TreeViewItem node) _ = LoadFolderBranch(node);
        }, RoutingStrategies.Bubble);
        FolderContents.AddHandler(TreeViewItem.CollapsedEvent, (_, e) =>
        {
            if (e.Source is TreeViewItem node)
            {
                node.Tag = null;
                foreach (var child in FolderTreeNodes(node.Items)) child.Tag = null;
            }
            if (folderTreeActive) UpdateSelectionActions();
        }, RoutingStrategies.Bubble);
        FolderContents.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(true) is { Header: Entry { Folder: false } entry } node &&
                IsAvailableFolderNode(node))
                OpenEntry(entry, fromFolderTree: true);
        };
        FolderContents.ContextRequested += (sender, e) =>
        {
            if (!e.TryGetPosition(FolderContents, out _)) return;
            if ((e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(true) is not { } node || !IsAvailableFolderNode(node))
                e.Handled = true;
            else if (!node.IsSelected) FolderContents.SelectedItem = node;
        };
        AttachItemMenu(FolderContents, PrimaryItemMenu(folderTree: true, out var updateMenu), () => FolderTreeSelection,
            () => SelectedFolderNode, updateMenu, afterShell: () => { if (FolderPreview.IsVisible) UpdateInspector(); });
    }

    void FocusFolderTree()
    {
        var target = SelectedFolderNode ?? FolderContents.Items.OfType<TreeViewItem>().FirstOrDefault();
        if (target == null) return;
        if (!ReferenceEquals(FolderContents.SelectedItem, target)) FolderContents.SelectedItem = target;
        target.Focus();
    }

    static IEnumerable<TreeViewItem> FolderTreeNodes(ItemCollection items)
    {
        foreach (var node in items.OfType<TreeViewItem>())
        {
            yield return node;
            foreach (var child in FolderTreeNodes(node.Items)) yield return child;
        }
    }

    static IEnumerable<Entry> FolderTreeEntries(ItemCollection items) => FolderTreeNodes(items).Select(node => node.Header).OfType<Entry>();

    Entry? FolderTreeDiffEntry()
    {
        if (FolderTreeSelection is not [Entry { Folder: false, IsArchiveMember: false } entry]) return null;
        entry.ApplyGit(primaryGit.Snapshot);
        return entry.Git != null ? entry : null;
    }

    void OpenFolderTreeDiff()
    {
        if (FolderTreeDiffEntry() is { Git: { } change, GitRoot: { } root } entry)
            ShowGitDiff(root, change, previewFile: entry);
        else Status.Text = "Select a file with Git changes.";
    }

    bool HandleFolderTreeShortcut(KeyEventArgs e, bool ctrl)
    {
        var entry = CurrentFolderTreeEntry;
        Action? action = e.Key switch
        {
            Key.Enter when entry != null && (ctrl || (e.KeyModifiers == KeyModifiers.None && !entry.Folder)) =>
                () => OpenEntry(entry, fromFolderTree: true),
            Key.C when ctrl => () => PutFiles(FolderTreeSelection, false),
            Key.C when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) => () => CopyEntryLocation(entry, tab.Folder),
            Key.X when ctrl => () => PutFiles(FolderTreeSelection, true),
            Key.V when ctrl && entry != null => () => PasteInto(entry.Folder ? entry.FullPath : ArchiveAwareParent(entry.FullPath)),
            Key.D when ctrl => OpenFolderTreeDiff,
            Key.E when ctrl => () => EditEntry(entry),
            Key.F2 when e.KeyModifiers == KeyModifiers.None => () => RenameEntries(FolderTreeSelection),
            Key.Delete when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift =>
                () => DeleteItems(FolderTreeSelection, permanent: e.KeyModifiers == KeyModifiers.Shift, other: false),
            _ => null
        };
        if (action == null && !(ctrl && e.Key == Key.Enter)) return false;
        e.Handled = true;
        action?.Invoke();
        return true;
    }

    /// <summary>Counts the Git changes under the previewed folder. Runs again when the Git status refreshes.</summary>
    void UpdateFolderGit()
    {
        var folder = folderPreviewEntry;
        int count = folder is { Folder: true, IsArchiveMember: false } && primaryGit.Snapshot is { } repo
            ? repo.Changes.Count(change => IsInside(change.Path, folder.FullPath)) : 0;
        FolderGit.IsVisible = count > 0;
        FolderGit.Text = $"{count:N0} changed {(count == 1 ? "file" : "files")} in Git";
    }

    static bool IsInside(string path, string folder) =>
        path.Length > folder.Length + 1 && path[folder.Length] is var separator &&
        (separator == Path.DirectorySeparatorChar || separator == Path.AltDirectorySeparatorChar) && path.StartsWith(folder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
