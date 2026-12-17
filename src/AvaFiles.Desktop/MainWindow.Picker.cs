using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    sealed record Choice(string Label, Action Run, bool KeepPickerOpen = false)
    {
        public override string ToString() => Label;
    }

    CancellationTokenSource? pickerSession, pickerFilter;
    Task<string[]>? pickerPaths, pickerChangedPaths, pickerWorktrees;
    string pickerFolder = "";
    string? pickerRepository;
    bool pickerOther, pickerFolderTree, choosingWorktree, pickerIncludeIgnored;

    void DismissPicker(object? sender, PointerPressedEventArgs e) { e.Handled = true; ClosePicker(); }
    void PickerClick(object? sender, RoutedEventArgs e) => ShowPicker();
    void ShowPicker() => ShowPicker("");

    /// <summary>Ctrl+Shift+P: the picker with commands listed, as after typing &gt;.</summary>
    void ShowCommands() => ShowPicker(">");

    void ShowPicker(string query)
    {
        pickerOther = OtherPane.IsVisible && (OtherPane.IsKeyboardFocusWithin || otherPaneActive);
        pickerFolderTree = !pickerOther && folderTreeActive;
        pickerFolder = pickerOther ? otherFolder ?? tab.Folder : tab.Folder;
        pickerRepository = !ArchiveLocation.IsArchiveLocation(pickerFolder) && Directory.Exists(pickerFolder)
            ? RepositoryFiles.FindRoot(pickerFolder) : null;
        pickerSession = new();
        pickerPaths = pickerChangedPaths = pickerWorktrees = null;
        choosingWorktree = pickerIncludeIgnored = false;
        ChangedPicker.IsVisible = pickerRepository != null;
        ChangedPicker.IsChecked = false;
        IndexedPicker.IsVisible = UseEverything;
        if (!IndexedPicker.IsVisible) IndexedPicker.IsChecked = false;
        UpdatePickerPlaceholder();
        Picker.IsVisible = true;
        PickerQuery.Text = query;
        PickerQuery.CaretIndex = query.Length;
        PickerQuery.Focus();
        UpdatePicker();
    }

    void ClosePicker()
    {
        Picker.IsVisible = false;
        pickerFilter?.Cancel();
        pickerSession?.Cancel();
        pickerSession?.Dispose();
        pickerSession = null;
        pickerPaths = pickerChangedPaths = pickerWorktrees = null;
        if (pickerFolderTree && HasFolderTree) ((Control?)SelectedFolderNode ?? FolderContents).Focus();
        else if (pickerOther) OtherFiles.Focus(); else Files.Focus();
    }

    void PickerChanged(object? sender, TextChangedEventArgs e) { if (Picker.IsVisible) UpdatePicker(); }

    void ChangedPickerChanged(object? sender, RoutedEventArgs e)
    {
        if (ChangedPicker.IsChecked == true) IndexedPicker.IsChecked = false;
        UpdatePickerPlaceholder();
        if (Picker.IsVisible) UpdatePicker();
    }

    void UpdatePickerPlaceholder() => PickerQuery.PlaceholderText = choosingWorktree ? "Find a worktree"
        : ChangedPicker.IsChecked == true ? "Find a changed file, or type > for commands"
        : IndexedPicker.IsChecked == true ? "Type words from a file or folder name" : "Find a file or folder, or type > for commands";

    async void UpdatePicker()
    {
        pickerFilter?.Cancel();
        using var request = new CancellationTokenSource();
        pickerFilter = request;
        string query = PickerQuery.Text?.Trim() ?? "";
        string root = pickerRepository ?? pickerFolder;
        bool other = pickerOther;
        PickerList.ItemsSource = null;
        try
        {
            Choice[] choices;
            if (choosingWorktree)
            {
                var (matches, status) = await FindWorktreeChoices(query, other, request.Token);
                request.Token.ThrowIfCancellationRequested();
                choices = matches;
                PickerStatus.Text = status;
            }
            else if (query.StartsWith('>'))
            {
                string filter = query[1..].Trim();
                bool tree = pickerFolderTree;
                Entry[] Items() => tree ? FolderTreeSelection : other ? OtherSelection : Selected;
                Entry? Current() => tree ? CurrentFolderTreeEntry : (other ? OtherFiles.SelectedItem : Files.SelectedItem) as Entry;
                Choice[] actions = [
                    .. !LocalHistoryAvailable || undoFiles.Count == 0 ? Array.Empty<Choice>() : [new Choice($"Undo {undoFiles[^1].Label}   Ctrl+Z", () => ReplayFiles(false))],
                    .. !LocalHistoryAvailable || redoFiles.Count == 0 ? Array.Empty<Choice>() : [new Choice($"Redo {redoFiles[^1].Label}   Ctrl+Y", () => ReplayFiles(true))],
                    new("Compare files", () => CompareFiles(other, Items())),
                    new("New folder", () => NewFolderIn(other ? otherFolder! : tab.Folder)),
                    new("Rename", () => RenameEntries(Items(), tree ? null : other ? OtherFiles : Files)),
                    new("Delete…", () => DeleteItems(Items(), permanent: false)),
                    new("Preview Git diff", () => { if (tree) OpenFolderTreeDiff(); else OpenSelectedGitDiff(other); }),
                    .. assistant == null ? Array.Empty<Choice>() : [new Choice(AskLabel, () => AskInRiverCode(Current()))],
                    .. fileLocks == null ? Array.Empty<Choice>() : [new Choice("Who is using this?", () => ShowEntryFileUsers(Items()))],
                    .. RiverThreadChoices(),
                    new("Open in editor at line", () => EditEntry(Current())),
                    new("Copy relative path and line", () => CopyEntryLocation(Current(), other ? otherFolder! : tab.Folder)),
                    new("Toggle terminal", ToggleTerminal),
                    new("New window", () => NewWindow(other ? otherFolder! : tab.Folder)),
                    new("Open terminal here", () => OpenTerminal(other ? otherFolder! : tab.Folder)),
                    new("SSH / SFTP · Connect to a remote host or Tailscale", () => ShowSftp(other)),
                    new("Open worktree in other pane", ChooseWorktree, KeepPickerOpen: true),
                    new(OtherPane.IsVisible ? "Close split pane" : "Split pane", () => ToggleSplit(this, new())),
                    new("Copy to other pane", () => TransferAcross(other, false, Items())),
                    new("Move to other pane", () => TransferAcross(other, true, Items())),
                    .. ListViewChoices(other)
                ];
                choices = actions.Where(a => FuzzyScore(a.Label, filter) >= 0).ToArray();
                PickerStatus.Text = "Commands";
            }
            else
            {
                string? indexStatus = null;
                bool useFolder = true;
                choices = [];
                if (IndexedPicker.IsVisible && IndexedPicker.IsChecked == true)
                {
                    (choices, indexStatus, useFolder) = await FindIndexedChoices(query, other, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                }
                if (useFolder)
                    (choices, indexStatus) = await FindFolderChoices(query, root, other, indexStatus,
                        ChangedPicker.IsChecked == true, request.Token);
                request.Token.ThrowIfCancellationRequested();
                PickerStatus.Text = indexStatus;
            }
            PickerList.ItemsSource = choices;
            PickerList.SelectedIndex = choices.Length == 0 ? -1 : 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) PickerStatus.Text = ex.Message; }
        finally { if (pickerFilter == request) pickerFilter = null; }
    }

    async Task<(Choice[] Choices, string Status)> FindFolderChoices(
        string query, string root, bool other, string? indexStatus, bool changedOnly, CancellationToken token)
    {
        string prefix = indexStatus == null ? "" : indexStatus + " · ";
        if (ArchiveLocation.IsArchiveLocation(root) || !Directory.Exists(root))
            return ([], prefix + "Use folder search here, or type > for commands.");
        PickerStatus.Text = prefix + (changedOnly ? "Reading changed files…" : "Finding files and folders in the current folder…");
        bool hidden = Hidden.IsChecked == true, ignored = pickerIncludeIgnored || IncludeIgnored.IsChecked == true;
        var session = pickerSession!.Token;
        var candidates = changedOnly ? pickerChangedPaths ??= FindChangedPickerFiles(root, hidden, session)
            // Folders end with a separator, so they read as folders in the list and open instead of being selected.
            : pickerPaths ??= Task.Run(() => SearchService.EnumerateEntries(root, hidden, ignored, session, new())
            .Select(entry => Path.GetRelativePath(root, entry.FullName) + (entry is DirectoryInfo ? Path.DirectorySeparatorChar : "")).ToArray(), session);
        string[] paths;
        try { paths = await candidates.WaitAsync(token); }
        catch (GitIgnoreRulesException ex)
        {
            token.ThrowIfCancellationRequested();
            return ([new Choice("Search including ignored files", RetryPickerWithIgnoredFiles, KeepPickerOpen: true)],
                prefix + ex.Message);
        }
        var matches = await RankPickerPaths(paths, query, token);
        string scope = changedOnly ? "Changed files · " + root : root;
        return (matches.Select(path => new Choice(path, () => JumpTo(Path.Combine(root, path), other))).ToArray(),
            $"{prefix}{matches.Length} shown · {(!changedOnly && ignored ? "Includes ignored files · " : "")}{scope}");
    }

    void RetryPickerWithIgnoredFiles()
    {
        pickerIncludeIgnored = true;
        pickerPaths = null;
        PickerQuery.Focus();
        if (IndexedPicker.IsChecked == true) IndexedPicker.IsChecked = false;
        else UpdatePicker();
    }

    static Task<string[]> FindChangedPickerFiles(string root, bool hidden, CancellationToken token) =>
        Task.Run(async () =>
        {
            var workspace = await GitWorkspace.ReadAsync(root, token);
            return workspace == null ? [] : SearchService.EnumerateChangedFiles(workspace, hidden, token, new())
                .Select(file => Path.GetRelativePath(root, file.FullName)).ToArray();
        }, token);

    void ChooseWorktree()
    {
        choosingWorktree = true;
        ChangedPicker.IsVisible = IndexedPicker.IsVisible = false;
        UpdatePickerPlaceholder();
        PickerQuery.Text = "";
        PickerQuery.Focus();
        UpdatePicker();
    }

    async Task<(Choice[] Choices, string Status)> FindWorktreeChoices(string query, bool other, CancellationToken token)
    {
        if (pickerRepository == null)
            return ([], "Open a folder in a Git worktree to list its worktrees.");
        PickerStatus.Text = "Reading Git worktrees…";
        pickerWorktrees ??= GitWorkspace.WorktreesAsync(pickerFolder, pickerSession!.Token, excludeCurrent: true);
        var paths = await pickerWorktrees.WaitAsync(token);
        var matches = await RankPickerPaths(paths, query, token);
        var choices = matches.Select(path => new Choice(path, () => OpenWorktree(path, other))).ToArray();
        return (choices, paths.Length == 0 ? "No other Git worktrees." : $"{choices.Length} shown · Open in the other pane");
    }

    async void OpenWorktree(string path, bool fromOther)
    {
        if (fromOther) await Browse(path);
        else
        {
            if (!OtherPane.IsVisible) SetSplitPane(true);
            await BrowseOther(path);
        }
    }

    static Task<string[]> RankPickerPaths(IEnumerable<string> paths, string query, CancellationToken token) =>
        Task.Run(() => paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            return (path, score: FuzzyScore(path, query));
        }).Where(hit => hit.score >= 0).OrderByDescending(hit => hit.score)
            .ThenBy(hit => hit.path, StringComparer.OrdinalIgnoreCase).Take(100).Select(hit => hit.path).ToArray(), token);

    internal static int FuzzyScore(string path, string query)
    {
        int position = 0, last = -2, score = 0;
        Span<char> needle = stackalloc char[1];
        foreach (char c in query)
        {
            if (char.IsWhiteSpace(c)) continue;
            needle[0] = c;
            int offset = path.AsSpan(position).IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            int at = offset < 0 ? -1 : position + offset;
            if (at < 0) return -1;
            score += 1 + (at == last + 1 ? 8 : 0) + (at == 0 || !char.IsLetterOrDigit(path[at-1]) || char.IsUpper(path[at]) ? 12 : 0);
            last = at;
            position = at + 1;
        }
        return score;
    }

    /// <summary>Opens a folder choice, or opens a file choice's folder and selects the file.</summary>
    async void JumpTo(string path, bool other)
    {
        if (!Path.EndsInDirectorySeparator(path)) { JumpToFile(path, other); return; }
        string folder = Path.TrimEndingDirectorySeparator(path);
        if (!other) { await Browse(folder); return; }
        var initialFocus = FocusManager?.GetFocusedElement();
        await BrowseOther(folder);
        var focus = FocusManager?.GetFocusedElement();
        if (OtherPane.IsVisible && (focus == null || focus == initialFocus)) OtherFiles.Focus();
    }

    async void JumpToFile(string path, bool other)
    {
        var parent = Path.GetDirectoryName(path)!;
        if (other)
        {
            var initialFocus = FocusManager?.GetFocusedElement();
            await BrowseOther(parent);
            if (RevealEntry(OtherFiles, path) is { } selected)
            {
                OtherFiles.SelectedItem = selected;
                OtherFiles.ScrollIntoView(selected);
                var focus = FocusManager?.GetFocusedElement();
                if (OtherPane.IsVisible && (focus == null || focus == initialFocus)) OtherFiles.Focus();
            }
        }
        else await Browse(parent, select: path);
    }
    void PickDoubleTap(object? sender, TappedEventArgs e) => RunChoice();
    void RunChoice()
    {
        if (PickerList.SelectedItem is Choice choice)
        {
            if (!choice.KeepPickerOpen) ClosePicker();
            choice.Run();
        }
    }

    static bool IsCommandsShortcut(KeyEventArgs e) =>
        e.Key == Key.P && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);

    void PickerShortcut(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: ClosePicker(); break;
            case Key.P when IsCommandsShortcut(e):
                if (choosingWorktree)
                {
                    // Leave the worktree list: the text typed there names a worktree, not a command.
                    choosingWorktree = false;
                    ChangedPicker.IsVisible = pickerRepository != null;
                    IndexedPicker.IsVisible = UseEverything;
                    UpdatePickerPlaceholder();
                    PickerQuery.Text = "";
                }
                if (PickerQuery.Text?.StartsWith('>') != true) PickerQuery.Text = ">" + PickerQuery.Text;
                PickerQuery.CaretIndex = PickerQuery.Text!.Length;
                PickerQuery.Focus();
                UpdatePicker();
                break;
            case Key.Tab:
                var targets = new Control[] { PickerQuery, ChangedPicker, IndexedPicker, PickerList }.Where(control => control.IsVisible).ToArray();
                int focused = Array.FindIndex(targets, c => c.IsKeyboardFocusWithin);
                int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                targets[(focused + step + targets.Length) % targets.Length].Focus();
                break;
            case Key.Enter:
                if (ChangedPicker.IsKeyboardFocusWithin) ChangedPicker.IsChecked = ChangedPicker.IsChecked != true;
                else if (IndexedPicker.IsKeyboardFocusWithin) IndexedPicker.IsChecked = IndexedPicker.IsChecked != true;
                else RunChoice();
                break;
            case Key.Up: case Key.Down:
                if (PickerList.ItemCount > 0) {
                    PickerList.SelectedIndex = Math.Clamp(PickerList.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, PickerList.ItemCount - 1);
                    PickerList.ScrollIntoView(PickerList.SelectedIndex);
                }
                break;
            default: return;
        }
        e.Handled = true;
    }

    void OpenAtLine() => EditEntry(Files.SelectedItem as Entry);
    void EditEntry(Entry? file)
    {
        if (file == null || file.IsArchiveMember || !File.Exists(file.FullPath)) { Status.Text = "Select a local file to edit."; return; }
        try { Process.Start(EditorCommand(file))?.Dispose(); }
        catch (Exception ex) { Status.Text = $"Set AVAFILES_EDITOR to an editor executable. {ex.Message}"; }
    }

    internal static ProcessStartInfo EditorCommand(Entry file)
    {
        string? configured = Environment.GetEnvironmentVariable("AVAFILES_EDITOR");
        string program = configured ?? "code";
        if (configured == null && OperatingSystem.IsWindows())
        {
            program = new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles }
                .Select(p => Path.Combine(Environment.GetFolderPath(p), p == Environment.SpecialFolder.LocalApplicationData ? "Programs" : "", "Microsoft VS Code", "Code.exe"))
                .FirstOrDefault(File.Exists) ?? "Code.exe";
        }
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        int line = file.Line ?? 1;
        switch (Path.GetFileNameWithoutExtension(program).ToLowerInvariant())
        {
            case "rider": case "rider64": case "idea": case "idea64":
                start.ArgumentList.Add("--line");
                start.ArgumentList.Add(line.ToString());
                start.ArgumentList.Add(file.FullPath);
                break;
            case "subl": case "sublime_text":
                start.ArgumentList.Add($"{file.FullPath}:{line}");
                break;
            default:
                start.ArgumentList.Add("--goto");
                start.ArgumentList.Add($"{file.FullPath}:{line}");
                break;
        }
        return start;
    }
    void CopyLocation() => CopyEntryLocation(Files.SelectedItem as Entry, tab.Folder);
    async void CopyEntryLocation(Entry? file, string folder)
    {
        if (file == null || Clipboard == null) return;
        try
        {
            string relative = file.IsRemote ? file.FullPath : file.IsArchiveMember ? ArchiveLocation.Parse(file.FullPath).MemberPath
                : Path.GetRelativePath(RepositoryFiles.FindRoot(folder) ?? folder, file.FullPath);
            string location = file.Line.HasValue ? $"{relative}:{file.Line}" : relative;
            await Clipboard.SetTextAsync(location);
            Status.Text = $"Copied {location}";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void OpenTerminal(string folder)
    {
        if (Sftp.IsRemote(folder)) { ShowTerminal(folder); return; }
        if (ArchiveLocation.IsArchiveLocation(folder) || !Directory.Exists(folder)) { Status.Text = "Open a local folder to start a terminal."; return; }
        try
        {
            var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe") :
                new ProcessStartInfo(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "x-terminal-emulator");
            start.WorkingDirectory = folder;
            if (OperatingSystem.IsMacOS()) { start.ArgumentList.Add("-a"); start.ArgumentList.Add("Terminal"); start.ArgumentList.Add(folder); }
            start.UseShellExecute = false;
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
