using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    string RecentFoldersFile => Path.Combine(Path.GetDirectoryName(settings)!, "recent-folders.json");
    readonly List<string> recentFolders = [];
    readonly List<Button> choices = [];
    int suggestionIndex = -1;
    CancellationTokenSource? completing;

    void InitializeNavigation()
    {
        try
        {
            if (File.Exists(RecentFoldersFile))
                recentFolders.AddRange((System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentFoldersFile)) ?? [])
                    .Where(p => !string.IsNullOrWhiteSpace(p)).Take(30));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        FollowFolder.IsChecked = File.Exists(FollowFile);
        foreach (var box in new[] { Address, OtherAddress })
        {
            box.GotFocus += (_, _) => Suggest(box);
            box.LostFocus += (_, _) => CloseSuggestions();
            box.TextChanged += (_, _) => { if (box.IsFocused) Suggest(box); };
        }
        SizeChanged += (_, _) => CloseSuggestions();
        Closed += (_, _) => CloseSuggestions();
        Breadcrumbs.FolderMenu = path => PathMenu(path, false);
        OtherBreadcrumbs.FolderMenu = path => PathMenu(path, true);
        Breadcrumbs.Subfolders = OtherBreadcrumbs.Subfolders = ChildFolders;
    }

    void RememberAddress(string path)
    {
        if (ArchiveLocation.IsArchiveLocation(path) || recentFolders.FirstOrDefault() == path) return;
        recentFolders.Remove(path);
        recentFolders.Insert(0, path);
        if (recentFolders.Count > 30) recentFolders.RemoveAt(30);
        SaveAddresses();
    }

    void SaveAddresses()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(RecentFoldersFile, System.Text.Json.JsonSerializer.Serialize(recentFolders));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void CloseSuggestions()
    {
        completing?.Cancel();
        Suggestions.IsVisible = false;
        SuggestionRows.Children.Clear();
        choices.Clear();
        suggestionIndex = -1;
    }

    async void Suggest(TextBox box)
    {
        CloseSuggestions();
        bool other = box == OtherAddress;
        string text = box.Text ?? "";
        string query = text == (other ? otherFolder : tab.Folder) ? "" : text.Trim();
        if (query.StartsWith("ssh ", StringComparison.Ordinal)) query = "sftp://" + query[4..];
        bool hidden = Hidden.IsChecked == true;
        using var request = new CancellationTokenSource();
        completing = request;
        try
        {
            string[] matches = [];
            if (query.Length > 0 && !Sftp.IsRemote(query) && !ArchiveLocation.IsArchiveLocation(query))
            {
                await Task.Delay(100, request.Token);
                try
                {
                    string expanded = TypedAddress(query);
                    if (Path.IsPathFullyQualified(expanded) && Path.GetDirectoryName(expanded) is { } parent)
                        matches = await Task.Run(() => FolderNavigation.Children(parent, hidden, request.Token, Path.GetFileName(expanded), 20), request.Token);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            }
            if (!box.IsFocused || request.IsCancellationRequested || box.TranslatePoint(new Point(0, box.Bounds.Height + 3), this) is not { } point) return;
            var seen = new HashSet<string>();
            void Group(string title, IEnumerable<string> values, bool removable = false)
            {
                bool header = false;
                foreach (string path in values)
                {
                    if (path == (other ? otherFolder : tab.Folder) || !seen.Add(path)) continue;
                    if (!header)
                    {
                        SuggestionRows.Children.Add(new TextBlock { Text = title, Classes = { "muted" }, FontSize = 11, Margin = new Thickness(9, 6, 0, 3) });
                        header = true;
                    }
                    var row = new Grid { ColumnDefinitions = new("*,Auto") };
                    var button = new Button
                    {
                        Tag = path, Classes = { "quiet", "place" }, Focusable = false, MinHeight = 29,
                        Content = new TextBlock { Text = path, TextTrimming = TextTrimming.PrefixCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
                    };
                    AutomationProperties.SetName(button, path);
                    ToolTip.SetTip(button, path);
                    button.Click += (_, _) => ChooseAddress(box, path);
                    choices.Add(button);
                    row.Children.Add(button);
                    if (removable)
                    {
                        var remove = new Button { Content = "×", Classes = { "quiet" }, Focusable = false, MinHeight = 28, Width = 30, Padding = default,
                            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
                        Grid.SetColumn(remove, 1);
                        AutomationProperties.SetName(remove, $"Remove {path} from history");
                        ToolTip.SetTip(remove, "Remove from history");
                        remove.Click += (_, _) => { recentFolders.Remove(path); SaveAddresses(); Suggest(box); };
                        row.Children.Add(remove);
                    }
                    SuggestionRows.Children.Add(row);
                }
            }
            bool Match(string p) => p.Contains(query, StringComparison.OrdinalIgnoreCase);
            Group("Folders", matches);
            Group("Recent", recentFolders.Where(p => !Sftp.IsRemote(p) && Match(p)), true);
            Group("Pinned", pins.Where(p => !Sftp.IsRemote(p) && Match(p)));
            Group("SSH / SFTP", recentFolders.Where(p => Sftp.IsRemote(p) && Match(p)), true);
            Group("Pinned SSH", pins.Where(p => Sftp.IsRemote(p) && Match(p)));
            Group("SSH hosts", (recentHosts ?? []).Select(host => "sftp://" + host).Where(Match));
            Suggestions.Width = box.Bounds.Width;
            Suggestions.Margin = new Thickness(point.X, point.Y, 0, 0);
            Suggestions.IsVisible = choices.Count > 0;
            ((ScrollViewer)Suggestions.Child!).ScrollToHome();
        }
        catch (OperationCanceledException) { }
        finally { if (completing == request) completing = null; }
    }

    void ChooseAddress(TextBox box, string path)
    {
        CloseSuggestions();
        (box == OtherAddress ? OtherFiles : Files).Focus();
        OpenPlace(path, box == OtherAddress);
    }

    bool SuggestionKey(KeyEventArgs e)
    {
        if (!Suggestions.IsVisible || e.KeyModifiers != KeyModifiers.None || !(Address.IsFocused || OtherAddress.IsFocused)) return false;
        var box = OtherAddress.IsFocused ? OtherAddress : Address;
        if (e.Key is Key.Up or Key.Down)
        {
            if (suggestionIndex >= 0) choices[suggestionIndex].Classes.Remove("active");
            suggestionIndex = suggestionIndex < 0 ? (e.Key == Key.Up ? choices.Count - 1 : 0)
                : (suggestionIndex + (e.Key == Key.Up ? -1 : 1) + choices.Count) % choices.Count;
            choices[suggestionIndex].Classes.Add("active");
            choices[suggestionIndex].BringIntoView();
        }
        else if (e.Key == Key.Enter && suggestionIndex >= 0) ChooseAddress(box, (string)choices[suggestionIndex].Tag!);
        else if (e.Key == Key.Tab)
        {
            var path = (string)choices[Math.Max(0, suggestionIndex)].Tag!;
            box.Text = Sftp.IsRemote(path) ? path : Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;
            box.CaretIndex = box.Text.Length;
        }
        else return false;
        return e.Handled = true;
    }

    async Task<string[]> ChildFolders(string path, CancellationToken token)
    {
        bool hidden = Hidden.IsChecked == true;
        if (Sftp.IsRemote(path))
            return (await ReadSftp(path, hidden, token)).Entries.Where(e => e.Folder).Select(e => e.FullPath).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return await Task.Run(() => ArchiveLocation.IsArchiveLocation(path)
            ? ReadArchiveFolder(path, hidden, token).Where(e => e.Folder).Select(e => e.FullPath).ToArray()
            : FolderNavigation.Children(path, hidden, token), token);
    }

    ContextMenu PathMenu(string path, bool other)
    {
        bool archive = ArchiveLocation.IsArchiveLocation(path);
        string name = Sftp.IsRemote(path) ? Sftp.Parse(path).Name : archive ? ArchiveLocation.Parse(path).Name :
            Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Menu("Open in new tab", () => OpenTab(path)));
            if (!archive) menu.Items.Add(Menu("Open in new window", () => NewWindow(path)));
            menu.Items.Add(Menu("Open in other pane", () => OpenPlace(path, !other)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Menu("Copy path", () => CopyPathText(path)));
            menu.Items.Add(Menu("Copy folder name", () => CopyPathText(name.Length == 0 ? path : name)));
            if (archive) return;
            menu.Items.Add(new Separator());
            bool pinned = pins.Contains(path);
            menu.Items.Add(Menu(pinned ? "Unpin from sidebar" : "Pin to sidebar", () => _ = SetPinned(path, !pinned)));
            menu.Items.Add(Menu("Open terminal here", () => OpenTerminal(path)));
            if (OperatingSystem.IsWindows() && !Sftp.IsRemote(path))
                menu.Items.Add(Menu("Properties", () => ShowProperties(path)));
        };
        return menu;
    }

    async void CopyPathText(string text)
    {
        try { if (Clipboard != null) await Clipboard.SetTextAsync(text); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    static extern bool SHObjectProperties(nint owner, uint type, string path, string? page);

    void ShowProperties(string path)
    {
        const uint filePath = 2;
        if (!SHObjectProperties(TryGetPlatformHandle()?.Handle ?? 0, filePath, path, null))
            Status.Text = "Could not open folder properties.";
    }
}
