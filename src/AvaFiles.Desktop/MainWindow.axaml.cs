using Avalonia.Collections;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow : Window
{
    sealed class FolderTab(string folder)
    {
        public string Folder = folder;
        public Stack<string> Back { get; } = new();
        public Stack<string> Forward { get; } = new();
    }

    readonly List<FolderTab> tabs = [];
    FolderTab tab;
    FolderTab? displayedTab;
    readonly List<string> pins = [];
    readonly string settings;
    readonly WindowsJumpList? jumpList;
    readonly FileSelectionRectangle primarySelectionRectangle, otherSelectionRectangle;
    readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    readonly List<Entry> rows = [];
    readonly AvaloniaList<Entry> visibleHits = [];
    /// <summary>Headings of a names-and-contents search. They appear once a name matches: File names first, then Contents.</summary>
    Entry? nameResults, contentResults;
    CancellationTokenSource? searchDelay;
    Task folderLoad = Task.CompletedTask;
    CancellationTokenSource? loading;
    FileSystemWatcher? watcher, otherWatcher;
    long viewVersion;
    bool searching, results, busy;
    public MainWindow() : this(null) { }
    public MainWindow(string? start) : this(start, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AvaFiles"))
    {
        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } executable &&
            !Path.GetFileName(executable).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            jumpList = new WindowsJumpList(executable);
            Opened += (_, _) => Dispatcher.UIThread.Post(UpdateJumpList, DispatcherPriority.Background);
            InitializeWinEOption(new WindowsWinEShortcut(executable));
        }
    }

    internal MainWindow(string? start, string settingsDirectory, IEverythingIndex? index = null)
    {
        settings = Path.Combine(settingsDirectory, "pins.json");
        InitializeComponent();
        InitializeMarkdownPreview();
        if (OperatingSystem.IsWindows()) UseWindowsTitleBar();
        OpenRiverCode = uri => RiverCodeDraft.Open(uri, Launcher.LaunchUriAsync);
        // Explorer passes a drive root as "C:\" in quotes, which arrives as C:" after argument parsing.
        start = start?.Trim().TrimEnd('"');
        if (start is { Length: 2 } && start[1] == ':') start += Path.DirectorySeparatorChar;
        string? startArchive = start != null && ArchiveLocation.IsZipFile(start) && File.Exists(start)
            ? Path.GetFullPath(start) : null;
        // A file path opens its folder with the file selected, the way Explorer reveals a file.
        string? startFile = startArchive == null && File.Exists(start) ? Path.GetFullPath(start!) : null;
        tab = new(Sftp.IsRemote(start) ? start! : Directory.Exists(start) ? Path.GetFullPath(start!) : startFile != null ? Path.GetDirectoryName(startFile)! : home);
        tabs.Add(tab);
        LoadPins();
        try { SetTheme(File.Exists(ThemeFile) && File.ReadAllText(ThemeFile).Trim() == "light"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetTheme(false); }
        LoadDensity();
        LoadMaterial();
        InitializePaneSizing();
        LoadPreviewPreference();
        LoadFolderViews();
        InitializeFileColumns();
        InitializeGitStatus();
        InitializeNavigation();
        Breadcrumbs.Connect(Address, async path => { Files.Focus(); await Browse(path); }, AcceptCrumbDrops);
        OtherBreadcrumbs.Connect(OtherAddress, async path =>
        {
            var initialFocus = FocusManager?.GetFocusedElement();
            await BrowseOther(path);
            var focus = FocusManager?.GetFocusedElement();
            if (OtherPane.IsVisible && (focus == null || focus == initialFocus)) OtherFiles.Focus();
        }, AcceptCrumbDrops);
        EnableNameNavigation(Files);
        EnableNameNavigation(OtherFiles);
        primarySelectionRectangle = new(Files, FilesSelectionOverlay);
        otherSelectionRectangle = new(OtherFiles, OtherFilesSelectionOverlay);
        InitializeFileDrag();
        InitializeTerminal();
        InitializePinOrder();
        everythingIndex = index ?? DefaultEverythingIndex();
        LoadEverythingOption();
        pins.RemoveAll(string.IsNullOrWhiteSpace);
        Files.ItemsSource = rows;
        Files.AddHandler(PointerPressedEvent, SelectContextItem, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, MouseNavigate, RoutingStrategies.Tunnel, handledEventsToo: true);
        fileLocks = DefaultFileLockFinder();
        InitializeFolderTree();
        AttachFileMenu(Files, PrimaryItemMenu(folderTree: false, out var updatePrimaryMenu), updatePrimaryMenu,
            PrimaryFolderMenu = FolderMenu(false, out var updateFolderMenu),
            () => !results && displayedTab == tab && loading == null && Address.Text == tab.Folder ? tab.Folder : null,
            updateFolderMenu);
        SizeChanged += (_, e) =>
        {
            Sidebar.Classes.Set("short", e.NewSize.Height < 630);
            bool compact = e.NewSize.Width < (compactLayout ? 1080 : 1020);
            if (compact != compactLayout)
            {
                compactLayout = compact;
                UpdateSortButton();
                if (!compact && compactPreviewDismissed)
                {
                    compactPreviewDismissed = false;
                    UpdateInspector();
                }
                else LayoutPreview();
            }
            else LayoutPreview();
        };
        InitializeSearchFilters();
        InitializeCommandBarFit();
        OtherAddress.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) UpdateAcrossButtons(); };
        OtherFiles.AddHandler(PointerPressedEvent, SelectContextItem, RoutingStrategies.Tunnel);
        var otherPreviewDiff = Menu("Preview Git diff   Ctrl+D", () => OpenSelectedGitDiff(true));
        var otherPhysical = new[] {
            Menu("Copy to other pane", () => TransferAcross(true, false)), Menu("Move to other pane", () => TransferAcross(true, true)),
            Menu("Cut", () => PutFiles(OtherSelection, true)), Menu("Copy", () => PutFiles(OtherSelection, false)),
            Menu("Rename", () => RenameEntries(OtherSelection, OtherFiles)),
            Menu("Delete…", () => DeleteItems(OtherSelection, permanent: false)) };
        var otherContext = new ContextMenu { ItemsSource = (MenuItem[]) [
            Menu("Open", OpenOther), otherPreviewDiff, Menu("Compare files", () => CompareFiles(true)),
            AssistantCommand(Menu(AskLabel, () => AskInRiverCode(true))), .. FileUsersMenu(true), ..otherPhysical] };
        AttachFileMenu(OtherFiles, otherContext, () =>
        {
            otherPreviewDiff.IsVisible = GitDiffEntry(OtherFiles) != null;
            bool physical = !OtherSelection.Any(entry => entry.IsArchiveMember);
            foreach (var action in otherPhysical) action.IsVisible = physical && (!OtherSelection.Any(i => i.IsRemote) || RemoteAction(OtherSelection, action.Header));
        }, OtherFolderMenu = FolderMenu(true, out var updateOtherFolderMenu), () => OtherReady ? otherFolder : null, updateOtherFolderMenu);
        InitializeRiverThreads();
        Query.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            bool hasQuery = !string.IsNullOrEmpty(Query.Text);
            SearchButton.IsVisible = searching || hasQuery;
            if (ErrorBox.IsVisible) { ErrorBox.IsVisible = false; Query.ClearValue(BorderBrushProperty); }
            StopSearch();
            if (hasQuery) _ = SearchAfterTyping();
            else if (results) _ = Browse(tab.Folder);
        };
        CodeView.TextArea.Bind(AvaloniaEdit.Editing.TextArea.SelectionBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("RiverTextSelection"));
        CodeView.TextArea.SelectionForeground = null;
        CodeView.TextArea.LeftMargins.Add(new Border { Width = 7, IsHitTestVisible = false });
        Opened += async (_, _) => await Browse(startArchive ?? tab.Folder, select: startFile);
        Activated += (_, _) => { UpdatePasteState(); RefreshDriveSpace(); };
        UpdatePasteState();
        Closing += ClosingDuringTransfer;
        Closed += (_, _) => { foreach (var connection in connections.Values) { connection.Files.Dispose(); connection.Ssh.Dispose(); } connections.Clear(); searchDelay?.Cancel(); pickerFilter?.Cancel(); pickerSession?.Cancel(); otherVersion++; otherArchiveLoading?.Cancel(); previewVersion++; previewRequest?.Cancel(); CancelFolderTreeReads(); highlighting?.Dispose(); image?.Dispose(); StopWatching(); StopOtherWatcher(); renameVersion++; loading?.Cancel(); };
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        BuildSidebar();
        InitializeHostStatus();
        RefreshDriveSpace();
    }

    internal void UseWindowsTitleBar()
    {
        if (CaptionButtons.IsVisible) return;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 38;
        CaptionButtons.IsVisible = true;
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            bool maximized = WindowState == WindowState.Maximized;
            string label = maximized ? "Restore window" : "Maximize";
            AutomationProperties.SetName(MaximizeButton, label);
            ToolTip.SetTip(MaximizeButton, label);
            MaximizeIcon.Data = Geometry.Parse(maximized ? "M5,5 V2 H14 V11 H11 M2,5 H11 V14 H2 Z" : "M3,3 H13 V13 H3 Z");
        };
    }

    void ToggleMaximized(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void MinimizeWindow(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    internal ContextMenu PrimaryFolderMenu { get; private set; } = null!;
    internal ContextMenu OtherFolderMenu { get; private set; } = null!;

    /// <summary>The app's commands for a right-click on a pane's empty space. ZIP folders are read-only.</summary>
    ContextMenu FolderMenu(bool other, out Action<string> update)
    {
        string Folder() => other ? otherFolder! : tab.Folder;
        var undo = Menu("Undo   Ctrl+Z", () => ReplayFiles(false));
        var redo = Menu("Redo   Ctrl+Y", () => ReplayFiles(true));
        var paste = Menu("Paste   Ctrl+V", () => { if (other ? OtherReady : PrimaryDestinationReady()) PasteInto(Folder()); });
        var newFolder = Menu("New folder   Ctrl+Shift+N", () => NewFolderIn(Folder()));
        var terminal = Menu("Open terminal here", () => OpenTerminal(Folder()));
        var refresh = Menu("Refresh   F5", () => { if (other) _ = RefreshOther(); else Refresh(this, new()); });
        var pin = Menu("Pin this folder", () => _ = SetPinned(Folder(), true));
        var viewMenus = ListViewMenus(other);
        update = folder =>
        {
            UpdateListViewMenus(viewMenus);
            bool writable = !ArchiveLocation.IsArchiveLocation(folder);
            // Paste stays enabled: the clipboard may have changed since the last probe, and Paste reports an empty one.
            pin.IsVisible = Sftp.IsRemote(folder) && !pins.Contains(folder);
            undo.IsVisible = writable && !Sftp.IsRemote(folder) && undoFiles.Count > 0;
            redo.IsVisible = writable && !Sftp.IsRemote(folder) && redoFiles.Count > 0;
            if (undo.IsVisible) undo.Header = $"Undo {undoFiles[^1].Label}   Ctrl+Z";
            if (redo.IsVisible) redo.Header = $"Redo {redoFiles[^1].Label}   Ctrl+Y";
            paste.IsVisible = writable;
            terminal.IsVisible = writable;
            newFolder.IsVisible = writable;
        };
        return new ContextMenu { ItemsSource = (MenuItem[])[paste, undo, redo, newFolder, terminal, pin, refresh, .. viewMenus] };
    }

    static MenuItem Menu(string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => action();
        return item;
    }

    string PinsFile => Path.Combine(Path.GetDirectoryName(settings)!, "sidebar-pins.json");

    (string Name, string Path, string Icon)[] KnownFolders() =>
    [
        ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "IconDesktop"),
        ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "IconDocuments"),
        ("Downloads", Path.Combine(home, "Downloads"), "IconDownloads"),
        ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "IconPictures"),
    ];

    /// <summary>
    /// The sidebar keeps one ordered pin list. Desktop, Documents, Downloads and Pictures start pinned and can be unpinned
    /// like any other folder. Before the first change, the list is the defaults plus the folders pinned in pins.json.
    /// </summary>
    void LoadPins()
    {
        try
        {
            if (File.Exists(PinsFile))
            {
                pins.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllText(PinsFile)) ?? []);
                return;
            }
            pins.AddRange(KnownFolders().Select(folder => folder.Path).Where(Directory.Exists).Distinct());
            if (File.Exists(settings))
                pins.AddRange((JsonSerializer.Deserialize<string[]>(File.ReadAllText(settings)) ?? []).Where(path => !pins.Contains(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    string? sidebarFolder;

    void BuildSidebar()
    {
        sidebarFolder = ActiveFolder();
        Places.Children.Clear(); Drives.Children.Clear(); Pins.Children.Clear();
        AddPlace(Places, "Home", home, "IconHome").ContextMenu = PathMenu(home, false);
        var known = KnownFolders();
        foreach (var path in pins)
        {
            var folder = known.FirstOrDefault(folder => folder.Path == path);
            bool root = Path.GetPathRoot(path) == path;
            var button = AddPlace(Pins, folder.Name ?? (Sftp.IsRemote(path) ? RemoteLabel(path) : new DirectoryInfo(path).Name), path, folder.Icon ?? (Sftp.IsRemote(path) ? "IconTerminal" : root ? "IconDrive" : "IconFolder"), pinned: true);
            var unpin = new MenuItem { Header = "Unpin from sidebar" };
            unpin.Click += async (_, _) => await SetPinned(path, false);
            int index = pins.IndexOf(path);
            var up = Menu("Move up   Alt+Up", () => MovePin(index, index - 1, focus: true));
            var down = Menu("Move down   Alt+Down", () => MovePin(index, index + 2, focus: true));
            up.IsEnabled = index > 0;
            down.IsEnabled = index < pins.Count - 1;
            button.ContextMenu = new ContextMenu { ItemsSource = new[] { up, down, unpin, Menu("Open in right pane", () => OpenPlace(path, true)) } };
        }
        if (pins.Count == 0) Pins.Children.Add(new TextBlock { Text = "No pinned folders", Margin = new Thickness(12, 5), Classes = { "muted" } });
        BuildDrives();
        BuildRecentHosts();
        UpdatePinLabel();
    }

    void UpdatePinLabel()
    {
        void Update(Button button, string? folder)
        {
            bool pinned = folder != null && pins.Contains(folder);
            string label = pinned ? "Unpin this folder" : "Pin this folder";
            button.Classes.Set("active", pinned);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.IsEnabled = folder != null && !ArchiveLocation.IsArchiveLocation(folder);
        }

        Update(PinButton, tab.Folder);
        Update(OtherPinButton, OtherReady ? otherFolder : null);
    }

    static IEnumerable<DriveInfo> SidebarDrives() => DriveInfo.GetDrives().Where(d => OperatingSystem.IsWindows() || d.Name == "/" ||
        d.Name.StartsWith("/media/") || d.Name.StartsWith("/Volumes/") || d.Name.StartsWith("/run/media/"));

    Button AddPlace(StackPanel panel, string label, string path, string icon, bool pinned = false, Button? parent = null)
    {
        var content = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
        var iconPath = SidebarIcon(icon);
        content.Children.Add(iconPath);
        if (pinned)
        {
            iconPath.Classes.Add("grip-swap");
            content.Children.Add(new Border { Classes = { "pin-grip" }, Child = new Avalonia.Controls.Shapes.Path { Data = (Geometry)this.FindResource("IconGrip")! },
                [ToolTip.TipProperty] = "Drag to reorder · Alt+Up / Alt+Down" });
        }
        content.Children.Add(new TextBlock { Text = label, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, [Grid.ColumnProperty] = 1 });
        if (pinned)
            content.Children.Add(new Avalonia.Controls.Shapes.Path { Data = (Geometry)this.FindResource("IconPin")!, Classes = { "pin-mark" },
                [Grid.ColumnProperty] = 2, [ToolTip.TipProperty] = "Pinned · right-click to unpin" });
        var button = new Button { Content = content, Classes = { "quiet", "place" } };
        AutomationProperties.SetName(button, pinned ? $"{label}, pinned" : label);
        ToolTip.SetTip(button, path);
        if (ActiveFolder() == path) button.Classes.Add("active");
        button.Click += (_, _) => OpenPlace(path, false);
        if (!Sftp.IsRemote(path) || Sftp.Parse(path).Path.Length != 0) AcceptDrops(button, _ => (path, button));
        if (Sftp.IsRemote(path) && parent == null) AddHostIndicator(button, content, path);
        panel.Children.Add(button);
        if (panel != Places && !ArchiveLocation.IsArchiveLocation(path)) AddBranch(panel, button, content, path, parent);
        return button;
    }

    Avalonia.Controls.Shapes.Path SidebarIcon(string icon) =>
        new() { Data = (Geometry)this.FindResource(icon)!, Classes = { "icon", "sidebar-icon" } };

    readonly record struct DriveSpace(long Free, long Total, string Label);
    readonly Dictionary<string, DriveSpace> driveSpace = [];
    bool readingDriveSpace;

    void BuildDrives()
    {
        Drives.Children.Clear();
        foreach (var drive in SidebarDrives()) AddDrive(drive.Name);
    }

    void AddDrive(string name)
    {
        var button = AddPlace(Drives, name, name, "IconDrive");
        button.ContextMenu = PathMenu(name, false);
        if (!driveSpace.TryGetValue(name, out var space) || space.Total <= 0) return;
        var row = (Grid)button.Content!;
        row.RowDefinitions = new("Auto,Auto");
        string free = FreeSpace(space.Free);
        row.Children.Add(new TextBlock { Text = free, FontSize = 11, Classes = { "muted" }, Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 2 });
        double used = 1 - (double)space.Free / space.Total;
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions { new(Math.Max(used, 0), GridUnitType.Star), new(Math.Max(1 - used, 0), GridUnitType.Star) } };
        var fill = new Border { Classes = { "space-used" } };
        fill.Classes.Set("full", used >= 0.9);
        bar.Children.Add(fill);
        row.Children.Add(new Border { Classes = { "space-bar" }, Child = bar, [Grid.RowProperty] = 1, [Grid.ColumnSpanProperty] = 3 });
        string label = space.Label.Length > 0 ? $"{space.Label} ({name.TrimEnd(Path.DirectorySeparatorChar)})" : name;
        ToolTip.SetTip(button, $"{label} · {free} of {Capacity(space.Total)}");
        AutomationProperties.SetName(button, $"{name}, {free}");
    }

    static string FreeSpace(long bytes) => Capacity(bytes) + " free";

    static string Capacity(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / 1099511627776d:0.#} TB",
        >= 10L << 30 => $"{bytes / 1073741824d:0} GB",
        >= 1L << 30 => $"{bytes / 1073741824d:0.#} GB",
        _ => $"{bytes / 1048576d:0} MB"
    };

    /// <summary>Reads free space off the UI thread, because a disconnected network drive can block for seconds.</summary>
    async void RefreshDriveSpace()
    {
        if (readingDriveSpace) return;
        readingDriveSpace = true;
        try
        {
            var read = await Task.Run(() => SidebarDrives().Select(drive =>
            {
                try { return (drive.Name, Space: drive.IsReady ? new DriveSpace(drive.AvailableFreeSpace, drive.TotalSize, drive.VolumeLabel) : default); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (drive.Name, Space: default(DriveSpace)); }
            }).ToArray());
            // Rebuild the drive rows only when what they show changes.
            static string Shown(DriveSpace space) => space.Total <= 0 ? "" : $"{FreeSpace(space.Free)} {space.Free * 50 / space.Total} {space.Label}";
            bool changed = read.Length != driveSpace.Count ||
                read.Any(drive => !driveSpace.TryGetValue(drive.Name, out var shown) || Shown(shown) != Shown(drive.Space));
            driveSpace.Clear();
            foreach (var (name, space) in read) driveSpace[name] = space;
            if (changed) BuildDrives();
        }
        finally { readingDriveSpace = false; }
    }

    void TabStrip()
    {
        Tabs.Children.Clear();
        Dictionary<string, int> occurrences = new(StringComparer.OrdinalIgnoreCase);
        // Tabs for different folders with the same name also show the parent folder, as in "src · ava-files".
        var sharedNames = tabs.GroupBy(item => ArchiveAwareName(item.Folder), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in tabs)
        {
            // The label and × are sibling buttons inside one chip so the active background spans both
            // without nesting interactive controls.
            string folderName = ArchiveAwareName(item.Folder);
            if (Sftp.IsRemote(item.Folder)) folderName = RemoteLabel(item.Folder);
            else if (sharedNames.Contains(folderName) &&
                Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(item.Folder) ?? "")) is { Length: > 0 } parent)
                folderName = $"{folderName} · {parent}";
            int occurrence = occurrences.GetValueOrDefault(folderName) + 1;
            occurrences[folderName] = occurrence;
            string name = occurrence == 1 ? folderName : $"{folderName} · {occurrence}";
            // A long folder name is trimmed, but the parent and number that tell tabs apart stay visible.
            string baseName = ArchiveAwareName(item.Folder), suffix = name[baseName.Length..];
            var chip = new StackPanel { Orientation = Orientation.Horizontal };
            var shell = new Border { Child = new Panel { Children = { chip, new Border { Classes = { "tab-accent" } } } }, Classes = { "tab" } };
            var button = new Button
            {
                Tag = name, Classes = { "quiet", "tab-label" }, MaxWidth = 200,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Content = new DockPanel
                {
                    Children =
                    {
                        new Avalonia.Controls.Shapes.Path { Classes = { "icon", "tab-folder" }, [DockPanel.DockProperty] = Dock.Left },
                        new TextBlock { Text = suffix, IsVisible = suffix.Length > 0, [DockPanel.DockProperty] = Dock.Right,
                            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                        new TextBlock { Text = baseName, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
                            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }
                    }
                }
            };
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, item.Folder);
            button.Click += async (_, _) => await ActivateTab(item);
            chip.Children.Add(button);
            if (item == tab)
            {
                shell.Classes.Add("active");
                // As in File Explorer, the taskbar and Alt+Tab name the folder the window shows.
                Title = $"{name} - Ava Files";
            }
            var close = new Button { Content = new Avalonia.Controls.Shapes.Path { Classes = { "icon", "tab-dismiss" } }, Classes = { "quiet", "tab-close" } };
            AutomationProperties.SetName(close, $"Close tab {name}");
            ToolTip.SetTip(close, item == tab ? "Close tab (Ctrl+W)" : $"Close tab {name}");
            close.Click += (_, _) => CloseTab(item);
            chip.Children.Add(close);
            Tabs.Children.Add(shell);
        }
        BackButton.IsEnabled = tab.Back.Count > 0;
        ForwardButton.IsEnabled = tab.Forward.Count > 0;
    }

    void TabScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll) return;
        double available = scroll.Viewport.Width + (TabListButton.IsVisible ? TabListButton.Width : 0);
        TabListButton.IsVisible = scroll.Extent.Width > available + 1;
        // A sliver of a cropped tab can look like an unrelated label at the edge.
        foreach (var chip in Tabs.Children)
        {
            double left = chip.Bounds.X - scroll.Offset.X;
            double visible = Math.Min(left + chip.Bounds.Width, scroll.Viewport.Width) - Math.Max(left, 0);
            chip.Opacity = visible > 0 && visible < 32 ? 0 : 1;
        }
    }

    void ListTabs(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu) return;
        menu.Items.Clear();
        Dictionary<string, int> occurrences = new();
        foreach (var item in tabs)
        {
            int occurrence = occurrences.GetValueOrDefault(item.Folder) + 1;
            occurrences[item.Folder] = occurrence;
            string label = occurrence == 1 ? item.Folder : $"{item.Folder} · {occurrence}";
            var choice = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, IsChecked = item == tab };
            choice.Click += async (_, _) => await ActivateTab(item);
            menu.Items.Add(choice);
        }
    }

    /// <summary>Shows a window opened with Ctrl+N. Checks replace it to inspect the window.</summary>
    internal static Action<MainWindow> ShowNewWindow { get; set; } = window => window.Show();

    /// <summary>Opens the active pane's folder in a new window, as Ctrl+N does in Explorer. Inside a ZIP it opens the archive.</summary>
    void NewWindow() => NewWindow(ActiveFolder());

    void NewWindow(string folder)
    {
        if (ArchiveLocation.IsArchiveLocation(folder))
        {
            try { folder = ArchiveLocation.Parse(folder).ArchivePath; }
            catch (ArgumentException) { folder = home; }
        }
        var window = jumpList != null ? new MainWindow(folder) : new MainWindow(folder, Path.GetDirectoryName(settings)!, everythingIndex);
        if (WindowState == WindowState.Normal)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Width = Bounds.Width;
            window.Height = Bounds.Height;
            window.Position = Position + new PixelPoint(32, 32);
        }
        ShowNewWindow(window);
    }

    void NewTab(object? sender, RoutedEventArgs e) => OpenTab(tab.Folder);

    async void OpenTab(string folder)
    {
        var added = tab = new(folder); tabs.Add(added);
        await Browse(tab.Folder);
        ShowActiveTab(added);
    }

    async Task ActivateTab(FolderTab item)
    {
        if (!tabs.Contains(item)) return;
        if (item != tab)
        {
            tab = item;
            await Browse(item.Folder);
        }
        ShowActiveTab(item);
    }

    void ShowActiveTab(FolderTab item)
    {
        Dispatcher.UIThread.Post(() =>
        {
            int index = tabs.IndexOf(item);
            if (tab == item && index >= 0 && index < Tabs.Children.Count) Tabs.Children[index].BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    async void CloseTab(FolderTab item)
    {
        int index = tabs.IndexOf(item);
        if (index < 0) return;
        if (tabs.Count == 1)
        {
            Close();
            return;
        }

        if (Tabs.IsKeyboardFocusWithin) Files.Focus();
        tabs.RemoveAt(index);
        if (item != tab)
        {
            TabStrip();
            return;
        }

        tab = tabs[Math.Min(index, tabs.Count - 1)];
        var next = tab;
        await Browse(next.Folder);
        ShowActiveTab(next);
    }

    async void TogglePin(object? sender, RoutedEventArgs e)
    {
        if (sender == OtherPinButton && !OtherReady) return;
        string folder = sender == OtherPinButton ? otherFolder! : tab.Folder;
        if (ArchiveDestinationBlocked(folder)) return;
        await SetPinned(folder, !pins.Contains(folder));
    }

    async Task SetPinned(string path, bool pinned)
    {
        if (pinned == pins.Contains(path)) return;
        PinButton.IsEnabled = OtherPinButton.IsEnabled = false;
        if (pinned) pins.Add(path); else pins.Remove(path);
        bool focusPinButton = Pins.IsKeyboardFocusWithin;
        BuildSidebar();
        // The unpinned row is gone. Move focus to the pin command.
        if (focusPinButton) PinButton.Focus();
        await SavePins(saved =>
        {
            saved.Remove(path);
            if (pinned) saved.Add(path);
        });
    }

    readonly SemaphoreSlim pinSave = new(1, 1);

    /// <summary>
    /// Saves a pin change. Other windows and processes write the same file, so the change is applied again to the list on
    /// disk now, under a lock file, and the file is replaced in one step. Saves run one at a time.
    /// </summary>
    async Task SavePins(Action<List<string>> change)
    {
        PinButton.IsEnabled = OtherPinButton.IsEnabled = false;
        await pinSave.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            using (LockFile(PinsFile + ".lock"))
            {
                var saved = pins.ToList();
                try
                {
                    if (File.Exists(PinsFile) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(PinsFile)) is { } stored)
                    {
                        saved = stored.Where(path => !string.IsNullOrWhiteSpace(path)).ToList();
                        change(saved);
                    }
                }
                catch (JsonException) { }
                var temp = PinsFile + "." + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, JsonSerializer.Serialize(saved));
                File.Move(temp, PinsFile, true);
                if (!saved.SequenceEqual(pins))
                {
                    pins.Clear();
                    pins.AddRange(saved);
                    BuildSidebar();
                }
            }
            UpdateJumpList();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally
        {
            pinSave.Release();
            UpdatePinLabel();
        }
    }

    void UpdateJumpList()
    {
        if (OperatingSystem.IsWindows()) jumpList?.UpdatePins(pins.Where(p => !Sftp.IsRemote(p)).ToArray());
    }

    void RecordFolderVisit(string folder)
    {
        RememberAddress(folder);
        if (Sftp.IsRemote(folder)) { RememberHost(Sftp.Parse(folder).Host); return; }
        if (OperatingSystem.IsWindows() && jumpList != null && !ArchiveLocation.IsArchiveLocation(folder) &&
            !pins.Contains(folder, StringComparer.OrdinalIgnoreCase))
            jumpList.RecordVisit(folder);
    }

    void StopWatching()
    {
        watcher?.Dispose();
        watcher = null;
    }

    void StopOtherWatcher()
    {
        otherWatcher?.Dispose();
        otherWatcher = null;
    }

    FileSystemWatcher? WatchFolder(string path, bool other = false)
    {
        bool queued = false;
        FileSystemWatcher? monitor = null;
        try
        {
            monitor = new FileSystemWatcher(path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            monitor.Created += FolderChanged;
            monitor.Deleted += FolderChanged;
            monitor.Renamed += FolderChanged;
            monitor.Changed += FolderChanged;
            monitor.EnableRaisingEvents = true;
            return monitor;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
        {
            monitor?.Dispose();
            return null;
        }

        void FolderChanged(object sender, FileSystemEventArgs args) => Dispatcher.UIThread.Post(async () =>
        {
            if (queued || sender != (other ? otherWatcher : watcher)) return;
            queued = true;
            do
            {
                await Task.Delay(250);
                if (sender != (other ? otherWatcher : watcher)) return;
            } while (renameEditor != null);
            queued = false;
            if (busy) return;
            if (other) await RefreshOther();
            else if (loading == null && !results)
                await Browse(tab.Folder, backgroundRefresh: true);
        });
    }

    CancellationTokenSource BeginLoad()
    {
        StopWatching();
        viewVersion++;
        loading?.Cancel();
        return loading = new();
    }

    Task Browse(string path, int history = 0, string? select = null, bool backgroundRefresh = false)
    {
        if (!backgroundRefresh) searchDelay?.Cancel();
        return folderLoad = LoadFolder(path, history, select, backgroundRefresh);
    }

    async Task LoadFolder(string path, int history, string? select, bool backgroundRefresh)
    {
        ClearSftpError(false);
        using var request = BeginLoad();
        bool hidden = Hidden.IsChecked == true;
        var previous = Files.ItemsSource is IList<Entry> shown && shown != visibleHits && shown != rows ? shown : null;
        var previousSnapshot = previous == null ? null : Snapshot(previous);
        bool refreshCurrent = !results && tab == displayedTab && path == tab.Folder && previous != null;
        bool preserve = Sftp.IsRemote(path) && displayedTab == tab;
        string? previousStatus = Status.Text;
        void PrepareListing()
        {
            searching = false; results = false;
            ShowScanning(false); ExitSearch.IsVisible = false;
            ShowFileColumns(true);
            FolderActions.IsVisible = true;
            ResultsHeading.IsVisible = false;
            ResetSearchFeedback();
            if (!refreshCurrent)
            {
                DismissDetachedGitPreview();
                ClearGitPane(false);
                // The focused row will be removed. Keep focus on the list while it changes.
                if (Files.IsKeyboardFocusWithin) Files.Focus();
                Files.ItemsSource = null;
                EmptyMessage.Text = "";
                Address.Text = path;
                TabStrip();
                if (sidebarFolder != ActiveFolder()) BuildSidebar();
            }
        }
        if (!preserve) PrepareListing();
        if (!backgroundRefresh) Status.Text = "Reading folder…";
        try
        {
            path = ArchiveAwareAddress(path, tab.Folder, home);
            bool archiveFolder = ArchiveLocation.IsArchiveLocation(path);
            List<Entry>? remote = null;
            if (Sftp.IsRemote(path))
            {
                (path, remote) = await ReadSftp(path, hidden, request.Token);
                if (request.IsCancellationRequested) return;
            }
            if (preserve) PrepareListing();
            FolderActions.IsVisible = !archiveFolder;
            if (archiveFolder) loadedSource = null;
            var (folderView, collapsed) = (ViewFor(path), CollapsedSections(false, path));
            var (sorted, entries, keepListing) = await Task.Run(() =>
            {
                var sorted = SortEntries(remote ?? (archiveFolder ? ReadArchiveFolder(path, hidden, request.Token) : ReadPhysicalFolder(path, hidden, request.Token)), folderView);
                var shown = GroupEntries(sorted, folderView, collapsed);
                return (sorted, shown, !archiveFolder && refreshCurrent && SameListing(previousSnapshot!, Snapshot(shown)));
            }, request.Token);
            if (request.IsCancellationRequested) return;
            if (view != folderView) { view = folderView; UpdateFileSortIndicator(); }
            bool navigated = displayedTab != tab || path != tab.Folder;
            if (path != tab.Folder)
            {
                UpdateFolderHistory(tab.Folder, history, tab.Back, tab.Forward);
                tab.Folder = path;
            }
            if (!keepListing)
            {
                // Read the selection now, not when the refresh started, so a click during the read is kept.
                var selection = refreshCurrent ? Selected.Select(e => e.FullPath).ToHashSet() : [];
                // Carry the known Git status over so the preview does not briefly lose a file's changes.
                if (refreshCurrent) foreach (var entry in sorted) entry.ApplyGit(primaryGit.Snapshot);
                if (Files.IsKeyboardFocusWithin) Files.Focus();
                restoringFolderSelection = folderPreviewEntry is { } preview && selection.Contains(preview.FullPath);
                try
                {
                    if (selection.Count > 0) Files.SelectedItems!.Clear();
                    Files.ItemsSource = entries;
                    if (selection.Count > 0) RestoreSelection(Files, entries, selection);
                }
                finally { restoringFolderSelection = false; }
            }
            displayedTab = tab;
            RefreshGitPane(path, false);
            rows.Clear(); visibleHits.Clear(); nameResults = contentResults = null;
            if (select != null)
            {
                Files.SelectedItem = RevealEntry(Files, select);
                if (Files.SelectedItem != null) Files.ScrollIntoView(Files.SelectedItem);
            }
            if (!backgroundRefresh) Address.Text = path;
            Breadcrumbs.SetLocation(path);
            Status.Text = $"{sorted.Count:N0} {(sorted.Count == 1 ? "item" : "items")}";
            EmptyMessage.Text = sorted.Count == 0 ? "This folder is empty." : "";
            if (!backgroundRefresh)
            {
                if (!refreshCurrent) TabStrip();
                // A new folder's rows were built before the read. Refresh and SFTP, which can connect a host, build them again.
                if (refreshCurrent || remote != null || sidebarFolder != ActiveFolder()) BuildSidebar();
                else UpdatePinLabel();
            }
            if (!keepListing || (!backgroundRefresh && folderPreviewEntry != null)) UpdateInspector();
            if (!archiveFolder && remote == null) watcher = WatchFolder(path);
            Query.IsEnabled = Mode.IsVisible = remote == null;
            Query.PlaceholderText = remote == null ? "Search this folder…" : "Search unavailable over SFTP";
            UpdateAcrossButtons();
            if (!backgroundRefresh && navigated) RecordFolderVisit(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                if (Files.IsKeyboardFocusWithin) Files.Focus();
                if (Sftp.IsRemote(path))
                {
                    Address.Text = tab.Folder;
                    Status.Text = preserve ? previousStatus : "";
                    if (preserve && !results && !Sftp.IsRemote(tab.Folder) && !ArchiveLocation.IsArchiveLocation(tab.Folder))
                        watcher = WatchFolder(tab.Folder);
                    ShowSftpError(path, false, ex);
                    return;
                }
                Files.ItemsSource = null; displayedTab = null;
                Status.Text = ex.Message; Address.Text = tab.Folder;
                FolderActions.IsVisible = !ArchiveLocation.IsArchiveLocation(tab.Folder);
                EmptyMessage.Text = "Could not open folder. Choose a location or refresh.";
                if (!backgroundRefresh) OfferFileUsers(ex, [DiskPath(path)]);
            }
        }
        finally { if (loading == request) loading = null; }
    }

    static List<Entry> ReadPhysicalFolder(string path, bool hidden, CancellationToken token)
    {
        List<Entry> list = [];
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (hidden || !HiddenItems.IsHidden(item.Name, item.Attributes))
                    list.Add(Entry.Read(item));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    static void UpdateFolderHistory(string previous, int direction, Stack<string> back, Stack<string> forward)
    {
        if (direction == -1)
        {
            back.Pop();
            forward.Push(previous);
        }
        else
        {
            back.Push(previous);
            if (direction == 1) forward.Pop();
            else forward.Clear();
        }
    }

    static List<Entry> SortEntries(IEnumerable<Entry> items, FolderView view)
    {
        bool descending = view.Descending;
        var grouped = items.OrderByDescending(e => e.Folder);
        var sorted = view.Order switch
        {
            1 => descending ? grouped.ThenByDescending(e => e.FileType, StringComparer.OrdinalIgnoreCase) : grouped.ThenBy(e => e.FileType, StringComparer.OrdinalIgnoreCase),
            2 => descending ? grouped.ThenByDescending(e => e.Bytes) : grouped.ThenBy(e => e.Bytes),
            3 => descending ? grouped.ThenByDescending(e => e.WriteTime) : grouped.ThenBy(e => e.WriteTime),
            _ => descending ? grouped.ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase) : grouped.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };
        return view.Order == 0 ? sorted.ToList() : sorted.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    void Sort(int field) => SetView(false, view with { Order = field, Descending = field == view.Order && !view.Descending });
    void ToggleGroup(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Entry { Group: { } group } header }) return;
        e.Handled = true;
        group.Toggle();
        int at = visibleHits.IndexOf(header) + 1;
        if (group.Expanded) visibleHits.InsertRange(at, group.Hits.Skip(1));
        else visibleHits.RemoveRange(at, group.Hits.Count - 1);
    }

    void SortName(object? s, RoutedEventArgs e) => Sort(0);
    void SortType(object? s, RoutedEventArgs e) => Sort(1);
    void SortSize(object? s, RoutedEventArgs e) => Sort(2);
    void SortDate(object? s, RoutedEventArgs e) => Sort(3);
    async void Back(object? s, RoutedEventArgs e)
    {
        if (tab.Back.TryPeek(out var path)) await Browse(path, -1, select: FolderEntryPath(tab.Folder));
    }
    async void Forward(object? s, RoutedEventArgs e) { if (tab.Forward.TryPeek(out var path)) await Browse(path, 1); }
    async void Up(object? s, RoutedEventArgs e)
    {
        string parent = ArchiveAwareParent(tab.Folder);
        if (parent.Length == 0) return;
        string? select = null;
        if (ArchiveLocation.IsArchiveLocation(tab.Folder))
        {
            var location = ArchiveLocation.Parse(tab.Folder);
            select = location.MemberPath.Length == 0 ? location.ArchivePath : tab.Folder;
        }
        await Browse(parent, select: select);
    }
    async void Refresh(object? s, RoutedEventArgs e) => await Browse(tab.Folder);
    void HiddenChanged(object? s, RoutedEventArgs e) { if (results) _ = Search(); else Refresh(s, e); }
    // A typed address reads like File Explorer's: %LOCALAPPDATA%, ~ and shell:Downloads expand.
    async void AddressKey(object? s, KeyEventArgs e) { if (e.Key == Key.Enter && Address.Text is { } path) { e.Handled = true; await Browse(TypedAddress(path)); Files.Focus(); } }
    bool compactLayout;
    void QueryKey(object? s, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; _ = Search(); } }
    void StartSearch(object? s, RoutedEventArgs e) { if (searching) StopSearch(); else _ = Search(); }
    void ClearSearch(object? s, RoutedEventArgs e) { Query.Text = ""; Query.Focus(); }

    void StopSearch()
    {
        searchDelay?.Cancel();
        if (searching) loading?.Cancel();
    }

    async Task SearchAfterTyping()
    {
        using var delay = new CancellationTokenSource();
        searchDelay = delay;
        try
        {
            await Task.Delay(350, delay.Token);
            await folderLoad.WaitAsync(delay.Token);
            if (!delay.IsCancellationRequested && displayedTab == tab)
            {
                searchDelay = null;
                await Search(automatic: true);
            }
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally { if (searchDelay == delay) searchDelay = null; }
    }

    void ShowScanning(bool scanning)
    {
        SearchButton.IsVisible = scanning || !string.IsNullOrEmpty(Query.Text);
        SearchButton.Content = scanning ? "Stop" : "Search";
        SearchButton.Classes.Set("stop", scanning);
        AutomationProperties.SetName(SearchButton, scanning ? "Stop search" : "Search");
        ToolTip.SetTip(SearchButton, scanning ? "Stop search and keep matches found so far (Esc)" : "Search (Enter)");
    }

    async Task Search(bool automatic = false)
    {
        filterSearchQueued = false;
        if (Sftp.IsRemote(tab.Folder)) { Status.Text = "Search is available in local folders."; return; }
        searchDelay?.Cancel();
        if (string.IsNullOrEmpty(Query.Text)) { await Browse(tab.Folder); Query.Focus(); return; }
        DismissDetachedGitPreview();
        using var request = BeginLoad();
        bool changedOnly = ChangedScope.IsChecked == true;
        var rootPath = RepoScope.IsChecked == true && !ArchiveLocation.IsArchiveLocation(tab.Folder) && Directory.Exists(tab.Folder)
            ? RepositoryFiles.FindRoot(tab.Folder) ?? tab.Folder : tab.Folder;
        if (ArchiveLocation.IsArchiveLocation(rootPath)) loadedSource = null;
        // Modes: 0 names and contents, 1 contents, 2 file names.
        var options = new SearchOptions(rootPath, Query.Text, Mode.SelectedIndex != 2, MatchCase.IsChecked == true,
            UseRegex.IsChecked == true, string.IsNullOrWhiteSpace(Glob.Text) ? "*" : Glob.Text, Hidden.IsChecked == true, LargeFiles.IsChecked == true, IncludeIgnored.IsChecked == true,
            unfilteredRepositories.Count == 0 ? null : unfilteredRepositories.ToHashSet(unfilteredRepositories.Comparer),
            AlsoNames: Mode.SelectedIndex == 0);
        ResetSearchFeedback();
        ShowFileColumns(false);
        FolderActions.IsVisible = false;
        ResultsHeading.IsVisible = true;
        ResultsHeading.Text = changedOnly ? "Reading changed files…" : $"Searching in {ArchiveAwareName(options.Root)}…";
        searching = results = true;
        UpdateFilterLabels();
        ExitSearch.IsVisible = true; ShowScanning(true);
        Files.SelectedItems?.Clear();
        rows.Clear(); visibleHits.Clear(); nameResults = contentResults = null;
        Files.ItemsSource = visibleHits; EmptyMessage.Text = ""; Status.Text = $"Searching {tab.Folder}…";
        const int limit = 10000;
        var coverage = new SearchCoverage();
        var index = !changedOnly && options.Contents && UseEverything ? everythingIndex : null;
        var indexCoverage = new EverythingSearch.Coverage();
        int fileCount = 0;
        MatchGroup? group = null;
        try
        {
            var token = request.Token;
            GitWorkspace? changed = null;
            if (changedOnly)
            {
                if (!ArchiveLocation.IsArchiveLocation(options.Root))
                    changed = await GitWorkspace.ReadAsync(options.Root, token);
                token.ThrowIfCancellationRequested();
                if (changed == null)
                {
                    ResultsHeading.IsVisible = false;
                    Status.Text = EmptyMessage.Text = "Open a folder in a Git worktree to search changed files.";
                    return;
                }
                options = options with { Root = changed.Root };
                ResultsHeading.Text = $"Searching changed files in {ArchiveAwareName(options.Root)}…";
            }
            var capped = await Task.Run(async () =>
            {
                const int maxBatch = 1024;
                var batch = new List<Entry>(maxBatch);
                var timer = Stopwatch.StartNew();
                int count = 0;
                Entry? resultFile = null;
                bool afterName = false;
                var hits = changed == null ? ArchiveAwareSearch(options, token, coverage, index, indexCoverage)
                    : SearchService.RunChangedFiles(options, changed, token, coverage).Select(hit => (hit, (ArchiveItem?)null));
                foreach (var (logicalHit, archiveItem) in hits)
                {
                    token.ThrowIfCancellationRequested();
                    bool newPath = resultFile?.FullPath != logicalHit.Path;
                    if (newPath)
                    {
                        resultFile = archiveItem == null ? Entry.ReadResultFile(logicalHit, options.Root) : ReadArchiveResult(archiveItem, options.Root);
                        if (changed != null) resultFile.ApplyGit(changed);
                        if (!logicalHit.IsDirectory) fileCount++;
                    }
                    // A file's first line hit after its name hit starts the file's group under Contents.
                    bool first = newPath || afterName;
                    afterName = logicalHit.IsNameMatch;
                    batch.Add(resultFile!.WithMatch(logicalHit, first)); count++;
                    if (batch.Count == maxBatch || count == 1 || timer.ElapsedMilliseconds >= 32 || count == limit)
                    {
                        await Flush(); timer.Restart();
                    }
                    if (count == limit) return true;
                }
                if (batch.Count > 0) await Flush();
                return false;
                async Task Flush()
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        var visible = new List<Entry>(batch.Count);
                        int previousGroupSize = group?.Hits.Count ?? 0;
                        foreach (var entry in batch)
                        {
                            rows.Add(entry);
                            entry.ApplyGit(changed ?? primaryGit.Snapshot);
                            if (entry.IsNameMatch)
                            {
                                AddNameResult(entry);
                                continue;
                            }
                            if (nameResults != null && contentResults == null)
                            {
                                contentResults = ResultHeading("Contents");
                                visible.Add(contentResults);
                            }
                            if (entry.GroupStart) contentResults?.Section!.Members.Add(entry);
                            if (entry.HasLine)
                            {
                                if (entry.GroupStart || group == null)
                                {
                                    group?.NotifyCountChanged(previousGroupSize);
                                    group = new();
                                    previousGroupSize = 0;
                                }
                                entry.Group = group;
                                group.Add(entry);
                            }
                            if ((group?.Expanded != false || entry.GroupStart) && contentResults?.Section!.Expanded != false) visible.Add(entry);
                        }
                        group?.NotifyCountChanged(previousGroupSize);
                        nameResults?.Section!.Changed();
                        contentResults?.Section!.Changed();
                        visibleHits.AddRange(visible);
                        ResultsHeading.Text = $"{rows.Count:N0} matches in {fileCount:N0} files   ·   Searching…";
                    });
                    batch.Clear();
                }
            }, token);
            if (loading != request) return;
            int documents = rows.Count(entry => entry.IsDocumentMatch);
            string documentCount = documents == 0 ? "" : $"  ·  {documents:N0} document {(documents == 1 ? "match" : "matches")}";
            int names = rows.Count(entry => entry.IsNameMatch);
            int contentFiles = rows.Count(entry => !entry.IsNameMatch && entry.GroupStart);
            int matchingLines = rows.Count - documents - names;
            string nameCount = names == 0 ? "" : $"{names:N0} matching {(names == 1 ? "name" : "names")}  ·  ";
            string summary = options.Contents && names > 0 && contentFiles == 0 ? $"{names:N0} matching {(names == 1 ? "name" : "names")}"
                : options.Contents
                ? $"{nameCount}{matchingLines:N0} matching {(matchingLines == 1 ? "line" : "lines")}{documentCount}  ·  {contentFiles:N0} {(contentFiles == 1 ? "file" : "files")}"
                : $"{rows.Count:N0} matching items";
            EverythingCoverageText.Text = indexCoverage.Summary;
            EverythingCoverageText.IsVisible = indexCoverage.Summary.Length > 0;
            if (capped && indexCoverage.Summary.Length > 0)
                EverythingCoverageText.Text += " · The search stopped at the result limit.";
            ShowSkippedRepositories(coverage.SkippedRepositories);
            ShowIgnored(options, coverage);
            if (rows.Count == 0) ShowNoMatches(options, coverage, changedOnly);
            ResultsHeading.IsVisible = false;
            Status.Text = capped ? "Showing the first 10,000 matches. Narrow your search to see more." : summary;
            if (options.Root != tab.Folder) Status.Text += $"   ·   {options.Root}";
            if (coverage.ArchiveReadLimitReached) Status.Text += "   ·   ZIP search size limit reached.";
        }
        catch (OperationCanceledException)
        {
            if (loading == request)
            {
                ResultsHeading.IsVisible = false;
                ShowSkippedRepositories(coverage.SkippedRepositories);
                ShowIgnored(options, coverage);
                Status.Text = $"Search stopped · partial results   ·   {rows.Count:N0} matches";
            }
        }
        catch (RegexParseException ex)
        {
            if (loading == request)
            {
                ResultsHeading.IsVisible = false;
                QueryError.Text = ex.Error == RegexParseError.UnterminatedBracket
                    ? "Missing ] in the .NET regex. Close the character class or use literal text."
                    : $"Check the .NET regex near character {ex.Offset}. {ex.Message}";
                ErrorBox.IsVisible = true;
                Query.BorderBrush = Brush.Parse("#E79F84");
                Status.Text = "Invalid pattern · Search did not run";
                if (!automatic)
                {
                    Query.Focus();
                    Query.CaretIndex = Math.Min(ex.Offset, Query.Text?.Length ?? 0);
                }
            }
        }
        catch (GitIgnoreRulesException ex)
        {
            if (loading == request)
            {
                ResultsHeading.IsVisible = false;
                if (rows.Count > 0)
                {
                    Status.Text = $"{ex.Message} Use Filters → Include ignored files to retry.";
                    return;
                }
                Status.Text = "Search interrupted";
                EmptyMessage.Text = ex.Message;
                RecoveryHint.Text = "Search without applying Git ignore rules.";
                RecoverButton.Content = "Include ignored files";
                RecoveryHint.IsVisible = RecoverButton.IsVisible = true;
            }
        }
        catch (Exception ex) { if (loading == request) { ResultsHeading.Text = "Search interrupted"; Status.Text = EmptyMessage.Text = ex.Message; } }
        finally
        {
            if (loading == request)
            {
                loading = null; searching = false; ShowScanning(false);
            }
        }
    }
}
