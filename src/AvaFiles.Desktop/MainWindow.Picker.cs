using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    sealed record Choice(string Label, Action Run)
    {
        public override string ToString() => Label;
    }

    CancellationTokenSource? pickerSession, pickerFilter;
    Task<string[]>? pickerPaths;
    string pickerRoot = "";
    bool pickerOther;

    void DismissPicker(object? sender, PointerPressedEventArgs e) { e.Handled = true; ClosePicker(); }
    void PickerClick(object? sender, RoutedEventArgs e) => ShowPicker();
    void ShowPicker()
    {
        pickerOther = OtherPane.IsKeyboardFocusWithin;
        string folder = pickerOther ? otherFolder ?? tab.Folder : tab.Folder;
        pickerRoot = !ArchiveLocation.IsArchiveLocation(folder) && Directory.Exists(folder) ? RepositoryFiles.FindRoot(folder) ?? folder : folder;
        pickerSession = new();
        pickerPaths = null;
        IndexedPicker.IsVisible = EverythingOption.IsChecked;
        if (!IndexedPicker.IsVisible) IndexedPicker.IsChecked = false;
        Picker.IsVisible = true;
        PickerQuery.Text = "";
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
        pickerPaths = null;
        if (pickerOther) OtherFiles.Focus(); else Files.Focus();
    }

    void PickerChanged(object? sender, TextChangedEventArgs e) { if (Picker.IsVisible) UpdatePicker(); }
    async void UpdatePicker()
    {
        pickerFilter?.Cancel();
        using var request = new CancellationTokenSource();
        pickerFilter = request;
        string query = PickerQuery.Text?.Trim() ?? "";
        string root = pickerRoot;
        bool other = pickerOther;
        PickerList.ItemsSource = null;
        try
        {
            Choice[] choices;
            if (query.StartsWith('>'))
            {
                string filter = query[1..].Trim();
                Choice[] actions = [
                    new("Compare files", () => CompareFiles(other)),
                    new("Ask in River Code", () => AskInRiverCode(other)),
                    new("Open in editor at line", () => EditEntry(other ? OtherFiles.SelectedItem as Entry : Files.SelectedItem as Entry)),
                    new("Copy relative path and line", () => CopyEntryLocation(other ? OtherFiles.SelectedItem as Entry : Files.SelectedItem as Entry, other ? otherFolder! : tab.Folder)),
                    new("Open terminal here", () => OpenTerminal(other ? otherFolder! : tab.Folder)),
                    new(OtherPane.IsVisible ? "Close split pane" : "Split pane", () => ToggleSplit(this, new())),
                    new("Copy to other pane", () => TransferAcross(other, false)),
                    new("Move to other pane", () => TransferAcross(other, true))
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
                    (choices, indexStatus) = await FindFolderChoices(query, root, other, indexStatus, request.Token);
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
        string query, string root, bool other, string? indexStatus, CancellationToken token)
    {
        string prefix = indexStatus == null ? "" : indexStatus + " · ";
        if (ArchiveLocation.IsArchiveLocation(root) || !Directory.Exists(root))
            return ([], prefix + "Use folder search here, or type > for commands.");
        PickerStatus.Text = prefix + "Finding files in the current folder…";
        bool hidden = Hidden.IsChecked == true, ignored = IncludeIgnored.IsChecked == true;
        var session = pickerSession!.Token;
        pickerPaths ??= Task.Run(() => SearchService.EnumerateEntries(root, hidden, ignored, session, new())
            .OfType<FileInfo>().Select(f => Path.GetRelativePath(root, f.FullName)).ToArray(), session);
        string[] paths = await pickerPaths.WaitAsync(token);
        var matches = await Task.Run(() => paths.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            return (path, score: FuzzyScore(path, query));
        }).Where(hit => hit.score >= 0).OrderByDescending(hit => hit.score)
            .ThenBy(hit => hit.path, StringComparer.OrdinalIgnoreCase).Take(100).ToArray(), token);
        return (matches.Select(hit => new Choice(hit.path, () => JumpToFile(Path.Combine(root, hit.path), other))).ToArray(),
            $"{prefix}{matches.Length} shown · {root}");
    }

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

    async void JumpToFile(string path, bool other)
    {
        var parent = Path.GetDirectoryName(path)!;
        if (other)
        {
            await BrowseOther(parent);
            OtherFiles.SelectedItem = OtherFiles.Items.OfType<Entry>().FirstOrDefault(e => e.FullPath == path);
            OtherFiles.ScrollIntoView(OtherFiles.SelectedIndex);
        }
        else await Browse(parent, select: path);
    }
    void PickDoubleTap(object? sender, TappedEventArgs e) => RunChoice();
    void RunChoice()
    {
        if (PickerList.SelectedItem is Choice choice) { ClosePicker(); choice.Run(); }
    }
    void PickerShortcut(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: ClosePicker(); break;
            case Key.Tab:
                Control[] targets = IndexedPicker.IsVisible ? [PickerQuery, IndexedPicker, PickerList] : [PickerQuery, PickerList];
                int focused = Array.FindIndex(targets, c => c.IsKeyboardFocusWithin);
                int step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                targets[(focused + step + targets.Length) % targets.Length].Focus();
                break;
            case Key.Enter:
                if (IndexedPicker.IsKeyboardFocusWithin) IndexedPicker.IsChecked = IndexedPicker.IsChecked != true;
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
            string relative = file.IsArchiveMember ? ArchiveLocation.Parse(file.FullPath).MemberPath
                : Path.GetRelativePath(RepositoryFiles.FindRoot(folder) ?? folder, file.FullPath);
            string location = file.Line.HasValue ? $"{relative}:{file.Line}" : relative;
            await Clipboard.SetTextAsync(location);
            Status.Text = $"Copied {location}";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    void OpenTerminal(string folder)
    {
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
