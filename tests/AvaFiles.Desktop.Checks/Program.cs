using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaFiles.Desktop;

if (args.FirstOrDefault() == "--everything-live")
{
    Environment.ExitCode = EverythingLiveCheck.Run(args);
    return;
}
if (args.FirstOrDefault() is "--river-code-live" or "--t3-code-live")
{
    Environment.ExitCode = RiverCodeLiveCheck.Run(args);
    return;
}

var sandbox = Directory.CreateTempSubdirectory("ava-checks-");
var settingsHome = Directory.CreateTempSubdirectory("ava-settings-");
try
{
    var root = sandbox.FullName;
    FileActions.CreateFolder(root, "Meeting notes");
    string notes = Path.Combine(root, "Meeting notes");
    if (!OperatingSystem.IsWindows())
    {
        var reference = Directory.CreateDirectory(Path.Combine(root, "umask reference"));
        Check(File.GetUnixFileMode(notes) == reference.UnixFileMode, "a new folder gets the default permissions");
        reference.Delete();
    }
    string report = Path.Combine(notes, "Planning.txt");
    File.WriteAllText(report, "December planning\nThe renewal deadline is Friday.");
    File.WriteAllText(Path.Combine(root, "Budget.csv"), "Name,Amount");
    FileActions.CreateFolder(root, "Archive");
    Check(FileActions.TopLevel([report, notes]).SequenceEqual([notes]), "overlapping selection");
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(notes, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    FileActions.Transfer(notes, Path.Combine(root, "Archive"), false);
    Check(File.Exists(Path.Combine(root, "Archive", "Meeting notes", "Planning.txt")), "nested copy");
    if (!OperatingSystem.IsWindows()) Check(File.GetUnixFileMode(Path.Combine(root, "Archive", "Meeting notes")) == File.GetUnixFileMode(notes), "directory permissions");
    try { FileActions.Transfer(notes, notes, false); throw new Exception("recursive copy allowed"); }
    catch (IOException) { }
    var moveSource = Directory.CreateDirectory(Path.Combine(root, "Volume move")).FullName;
    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(moveSource, "nested")).FullName, "locked.txt"), "read-only");
    File.SetAttributes(Path.Combine(moveSource, "nested", "locked.txt"), FileAttributes.ReadOnly);
    var moveTarget = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Other volume")).FullName, "Volume move");
    FileActions.MoveDirectoryByCopy(moveSource, moveTarget);
    Check(!Directory.Exists(moveSource) && File.ReadAllText(Path.Combine(moveTarget, "nested", "locked.txt")) == "read-only"
        && Directory.GetDirectories(Path.GetDirectoryName(moveTarget)!).Length == 1, "folder move across volumes copies, then deletes the source");
    File.SetAttributes(Path.Combine(moveTarget, "nested", "locked.txt"), FileAttributes.Normal);
    Directory.Delete(Path.GetDirectoryName(moveTarget)!, true);
    try { FileActions.CreateFolder(root, "Meeting notes"); throw new Exception("folder collision"); }
    catch (IOException) { }
    FileActions.Transfer(Path.Combine(root, "Budget.csv"), notes, true);
    Check(!File.Exists(Path.Combine(root, "Budget.csv")) && File.Exists(Path.Combine(notes, "Budget.csv")), "move");

    AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont().SetupWithoutStarting();
    // Checks double-click files in temporary folders. Record those opens instead of starting the default app.
    MainWindow.ShellOpen = _ => { };
    // Everything is used automatically when it runs, so keep checks away from a real client on this machine.
    MainWindow.DefaultEverythingIndex = () => null;
    // No installed assistant by default. A manual selection can still open drafts without a CLI.
    MainWindow.ResolveAssistant = choice => Task.FromResult<(CodeAssistant?, IRiverCodeThreads?)>(
        (choice == "rivercode" ? CodeAssistant.River : null, null));
    RenameChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    FileMenuChecks.Run(root, settingsHome.FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    ArchiveChecks.Run(root, settingsHome.FullName, Wait, Check);
    Console.WriteLine("Passed ZIP browsing, search, preview and read-only checks.");
    var window = new MainWindow(root, settingsHome.FullName);
    window.UseWindowsTitleBar();
    window.Show();
    T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
    var list = Find<ListBox>("Files");
    var status = Find<TextBlock>("Status");
    Wait(() => list.ItemCount == 2 && status.Text!.StartsWith("2 items"));
    var query = Find<TextBox>("Query");
    window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
    window.KeyTextInput("renew");
    Check(!Find<Button>("ExitSearch").IsVisible, "typing leaves the folder visible during debounce");
    window.KeyTextInput("al");
    Check(query.Text == "renewal", "keyboard text reaches the search field");
    Wait(() => list.ItemCount == 2 && status.Text!.StartsWith("2 matching line"));
    Check(query.IsKeyboardFocusWithin && query.Text == "renewal", "live search keeps typing focus");
    query.Text = "Amount";
    Wait(() => list.Items.OfType<Entry>().SingleOrDefault(e => e.Name == "Budget.csv") != null && status.Text!.StartsWith("1 matching line"));
    query.Text = "";
    Wait(() => status.Text == "2 items" && !Find<Button>("ExitSearch").IsVisible);
    query.Text = "Amount";
    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    Check(Find<Button>("ExitSearch").IsVisible, "Enter starts the search immediately");
    Wait(() => status.Text!.StartsWith("1 matching line"));
    var clearQuery = Find<Button>("ClearQuery");
    Check(clearQuery.IsVisible && Avalonia.Automation.AutomationProperties.GetName(clearQuery) == "Clear search", "a query shows the clear button");
    clearQuery.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text == "2 items" && query.Text == "" && !clearQuery.IsVisible && query.IsKeyboardFocusWithin);
    query.Text = "Amount";
    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    Wait(() => status.Text!.StartsWith("1 matching line") && Equals(Find<Button>("SearchButton").Content, "Search"));
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Wait(() => status.Text == "2 items" && query.Text == "");
    query.Text = "missing";
    Find<TextBox>("Address").Text = notes;
    Find<TextBox>("Address").Focus();
    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    Wait(() => status.Text == "2 items" && list.Items.OfType<Entry>().Any(e => e.Name == "Budget.csv"));
    var pause = System.Diagnostics.Stopwatch.StartNew();
    Wait(() => pause.ElapsedMilliseconds >= 600);
    Check(status.Text == "2 items", "navigation cancels a queued search");
    Find<Button>("BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text == "2 items" && list.Items.OfType<Entry>().Any(e => e.Name == "Archive"));
    query.Focus();
    query.Text = "renewal";
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    pause.Restart();
    Wait(() => pause.ElapsedMilliseconds >= 600);
    Check(status.Text == "2 items", "Escape cancels the pending search");
    var searchButton = Find<Button>("SearchButton");
    searchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(Equals(searchButton.Content, "Stop") && searchButton.Classes.Contains("stop")
        && Avalonia.Automation.AutomationProperties.GetName(searchButton) == "Stop search", "active scan exposes Stop");
    searchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text!.Contains("partial results") && Equals(searchButton.Content, "Search"));
    Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => list.ItemCount == 2 && status.Text!.StartsWith("2 matching line") && Equals(Find<Button>("SearchButton").Content, "Search"));
    list.SelectedIndex = 0;
    ViewChecks.SetPreview(window, true);
    Wait(() => Find<TextBlock>("PreviewStatus").Text!.Contains("Line 2"));
    var code = Find<AvaloniaEdit.TextEditor>("CodeView");
    Check(code.IsReadOnly && code.ShowLineNumbers && code.SelectedText == "renewal", "matching range in read-only editor");
    var inlineInfo = Find<TextBlock>("InlinePreviewInfo");
    Check(inlineInfo.IsEffectivelyVisible && inlineInfo.Text == ((Entry)list.SelectedItem!).Size &&
        !Find<Grid>("GitPreviewModes").IsVisible, "ordinary file shows its size beside the name without a tab row");
    Check(!Find<WrapPanel>("FilterPanel").IsVisible, "filters collapsed by default");
    if (args.Length == 1) window.CaptureRenderedFrame()!.Save(args[0], Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    ViewChecks.Run(window, (ready, label) => Wait(ready, label), Check, args.Length == 1 ? args[0] : null);
    WinEShortcutChecks.Run(root, settingsHome.FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    Find<Button>("RevealButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => list.SelectedItem is Entry { Name: "Planning.txt", Line: null });
    var listingBeforeRefresh = list.ItemsSource;
    var selectedFile = (Entry)list.SelectedItem!;
    window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
    Wait(() => status.Text == $"{list.ItemCount:N0} {(list.ItemCount == 1 ? "item" : "items")}");
    Check(ReferenceEquals(list.ItemsSource, listingBeforeRefresh) && ReferenceEquals(list.SelectedItem, selectedFile),
        "refresh preserves the unchanged listing and selected row");
    File.AppendAllText(selectedFile.FullPath, "\nupdated");
    Wait(() => list.SelectedItem is Entry refreshed && refreshed.FullPath == selectedFile.FullPath && refreshed.Bytes > selectedFile.Bytes);
    Find<Button>("BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Find<TextBox>("Address").Text == root && status.Text!.StartsWith("2 items"));
    var mousePoint = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), window)!.Value;
    window.MouseDown(mousePoint, MouseButton.XButton2);
    window.MouseUp(mousePoint, MouseButton.XButton2);
    Wait(() => Find<TextBox>("Address").Text != root, "mouse forward button");
    window.MouseDown(mousePoint, MouseButton.XButton1);
    window.MouseUp(mousePoint, MouseButton.XButton1);
    Wait(() => Find<TextBox>("Address").Text == root && status.Text!.StartsWith("2 items"), "mouse back button");
    File.WriteAllText(Path.Combine(root, "external.txt"), "external change");
    Wait(() => list.ItemCount == 3);
    File.WriteAllText(Path.Combine(root, "SearchExample.cs"), "class Example\n{\n    string a = \"alpha\";\n    string b = \"alpha\";\n}");
    Find<TextBox>("Query").Text = "alpha";
    Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text!.StartsWith("2 matching line") && list.Items.OfType<Entry>().All(hit => hit.Name == "SearchExample.cs"));
    var header = list.Items.OfType<Entry>().First();
    Check(header.Group!.Hits.Count == 2 && list.Items.OfType<Entry>().Last().GroupStart == false, "related lines share one file heading");
    list.SelectedIndex = 1;
    Wait(() => code.IsVisible && code.SelectedText == "alpha");
    Find<Button>("ExpandPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(!Find<Grid>("Listing").IsVisible, "expanded source preview");
    Find<Button>("ExpandPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    ViewChecks.SetPreview(window, false);
    window.Width = 860; window.Height = 540;
    Wait(() => !Find<Border>("Inspector").IsVisible && Find<Grid>("Listing").IsVisible);
    if (args.Length == 1) ViewChecks.Save(window, args[0], "compact-search");
    var selectedMenu = Find<Button>("SelectedMenu");
    var cmdEnd = Find<Button>("SplitButton").TranslatePoint(default, window)!.Value.X;
    Check(selectedMenu.IsEffectivelyVisible && Find<ToggleButton>("FilterToggle").TranslatePoint(new Point(Find<ToggleButton>("FilterToggle").Bounds.Width, 0), window)!.Value.X < cmdEnd,
        "compact selection actions and search filters fit in the command bar");
    double listWidth = list.Bounds.Width;
    var currentHit = list.SelectedItem;
    query.Focus();
    window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
    Check(!Find<Border>("Inspector").IsVisible, "typing Space in search leaves drawer closed");
    list.ContainerFromIndex(list.SelectedIndex)!.Focus();
    window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
    Wait(() => Find<Border>("Inspector").IsVisible && code.IsVisible);
    if (args.Length == 1) ViewChecks.Save(window, args[0], "compact");
    Check(listWidth == list.Bounds.Width && list.SelectedItem == currentHit, "opening drawer preserves list width and selection");
    window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
    Wait(() => list.SelectedIndex == 0 && code.SelectedText == "alpha");
    Check(Find<TextBlock>("DrawerPosition").Text == "1 of 2","drawer position follows arrow navigation");
    window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
    Wait(() => code.IsKeyboardFocusWithin);
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Wait(() => code.SelectionLength == 0 && code.IsKeyboardFocusWithin);
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Wait(() => list.IsKeyboardFocusWithin && Find<Border>("Inspector").IsVisible);
    window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
    Wait(() => !Find<Border>("Inspector").IsVisible && list.IsKeyboardFocusWithin);
    var fold = list.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, header));
    fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(list.ItemCount == 1, "collapse duplicate hits");
    fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(list.ItemCount == 2, "expand duplicate hits");
    Find<TextBox>("Query").Text = "renewal";
    Find<TextBox>("Glob").Text = "*.cs";
    void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Click("SearchButton");
    Wait(() => Find<Button>("RecoverButton").IsVisible);
    Click("RecoverButton");
    Wait(() => status.Text!.StartsWith("2 matching line"));
    Find<CheckBox>("UseRegex").IsChecked = true;
    Find<TextBox>("Query").Text = "[";
    Click("SearchButton");
    Wait(() => Find<Border>("ErrorBox").IsVisible);
    Check(Find<TextBlock>("QueryError").Text!.Contains("Missing ]"), "actionable regex validation");
    Click("LiteralButton");
    Wait(() => status.Text!.StartsWith("0 matching line") && !Find<Border>("ErrorBox").IsVisible);
    File.WriteAllBytes(Path.Combine(root,"pixel.png"),Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAEUlEQVR4nGP8f4YBApgYYAAAIYEBz5ZbABEAAAAASUVORK5CYII="));
    Click("ExitSearch");
    Wait(()=>list.Items.OfType<Entry>().Any(item=>item.Name=="pixel.png"));
    list.SelectedItem=list.Items.OfType<Entry>().Single(item=>item.Name=="pixel.png");
    var previewToggle=Find<ToggleButton>("InspectorToggle");
    previewToggle.IsChecked=true; previewToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Find<ScrollViewer>("ImageScroll").IsVisible || !string.IsNullOrEmpty(Find<TextBlock>("PreviewText").Text) && Find<TextBlock>("PreviewText").Text != "Loading preview…");
    Check(Find<TextBlock>("PreviewStatus").Text!.Contains("3 × 2"), $"Image preview: {Find<TextBlock>("PreviewText").Text}");
    CheckDeveloperWorkflow(window, root);
    CompareChecks.Run(window, Directory.CreateDirectory(Path.Combine(root, "comparison")).FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    var closeWindow = Find<StackPanel>("CaptionButtons").Children.OfType<Button>()
        .Single(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Close window");
    closeWindow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => !window.IsVisible, "caption close closes the window");
    var tabWindow = new MainWindow(root, settingsHome.FullName) { Width = 860 };
    tabWindow.UseWindowsTitleBar();
    tabWindow.Show();
    try { ViewChecks.CheckTabLayout(tabWindow, root, Wait, Check, args.Length == 1 ? args[0] : null); }
    finally { tabWindow.Close(); }
    var shortcutWindow = new MainWindow(root, settingsHome.FullName);
    shortcutWindow.Show();
    try
    {
        var shortcutFiles = shortcutWindow.FindControl<ListBox>("Files")!;
        Wait(() => shortcutFiles.ItemCount > 0);
        shortcutFiles.Focus();
        shortcutWindow.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        Wait(() => !shortcutWindow.IsVisible, "Ctrl+W closes the window when one tab remains");
    }
    finally { shortcutWindow.Close(); }
    ColumnChecks.Run(root, settingsHome.FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    SelectionRectangleChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    ClipboardChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    SidebarChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    FileDragChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    SkippedRepositoryChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    StartPathChecks.Run(Wait, Check);
    TypedAddressChecks.Run(Wait, Check);
    PickerCommandsChecks.Run(Wait, Check);
    FileUsersChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    DeleteChecks.Run(Wait, Check);
    PinMergeChecks.Run(Wait, Check);
    TerminalChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    FolderPreviewChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    ViewChecks.CheckPreviewPreference(Wait, Check, args.Length == 1 ? args[0] : null);
    MarkdownPreviewChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    PaneChecks.Run(root, settingsHome.FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    BreadcrumbChecks.Run(root, settingsHome.FullName, Wait, Check, args.Length == 1 ? args[0] : null);
    GitDiffChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    GitSearchChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    CombinedSearchChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    EverythingChecks.Run(args.Length == 1 ? args[0] : null);
    KeyboardNavigationChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    GroupingChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    TransferChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    RiverCodeThreadChecks.Run(Wait, Check, args.Length == 1 ? args[0] : null);
    Console.WriteLine("Passed desktop checks for navigation, search, preview, ZIP browsing, editor handoff, picker, split transfers and cut/paste.");
}
finally
{
    sandbox.Delete(true); settingsHome.Delete(true);
}

static void Check(bool success, string label)
{
    if (!success) throw new Exception(label);
}
static void Wait(Func<bool> ready, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string? condition = null)
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    do
    {
        Dispatcher.UIThread.RunJobs();
        if (ready()) return;
        Thread.Sleep(10);
    } while (timer.Elapsed < TimeSpan.FromSeconds(8));
    throw new TimeoutException($"Desktop state did not settle: {condition}");
}

static void CheckDeveloperWorkflow(MainWindow window, string root)
{
    T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
    void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
    var list = Find<ListBox>("Files");
    var other = Find<ListBox>("OtherFiles");
    var status = Find<TextBlock>("Status");
    window.Width = 1280;
    string repo = Directory.CreateDirectory(Path.Combine(root, "workflow")).FullName;
    using (var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "init -q") { WorkingDirectory = repo })!)
    { git.WaitForExit(); Check(git.ExitCode == 0, "test repository"); }
    string src = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
    string dest = Directory.CreateDirectory(Path.Combine(repo, "dest")).FullName;
    File.WriteAllText(Path.Combine(repo, ".gitignore"), "*.generated\n");
    string source = Path.Combine(src, "MainWindow.Preview.cs");
    File.WriteAllText(source, "first line\nunique_phrase");
    File.WriteAllText(Path.Combine(repo, "omit.generated"), "unique_phrase");
    File.WriteAllText(Path.Combine(repo, "readme.md"), "unique_phrase");
    void Address(string control, string path)
    {
        var box = Find<TextBox>(control);
        box.Focus(); box.Text = path; Key(PhysicalKey.Enter);
    }
    Address("Address", src);
    Wait(() => list.Items.OfType<Entry>().Any(e => e.FullPath == source));
    Find<TextBox>("Query").Text = "unique_phrase";
    Find<CheckBox>("RepoScope").IsChecked = true;
    Click("SearchButton");
    Wait(() => status.Text!.StartsWith("2 matching line"));
    list.SelectedItem = list.Items.OfType<Entry>().Single(e => e.Line == 2);
    list.Focus();
    Key(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
    Wait(() => status.Text!.StartsWith("Copied src") && status.Text.EndsWith("MainWindow.Preview.cs:2"));
    using (var remote = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
        "git", "remote add origin git@github.com:example/river-demo.git") { WorkingDirectory = repo })!)
    { remote.WaitForExit(); Check(remote.ExitCode == 0, "fixture remote"); }
    Check(RiverCodeDraft.GitHubRepository("https://example:secret@github.com/team/app.git") == "team/app" &&
        RiverCodeDraft.GitHubRepository("ssh://git@github.com/team/app.git") == "team/app" &&
        RiverCodeDraft.GitHubRepository("https://github.com.invalid/team/app") == null, "GitHub remote normalization");
    var encoded = new RiverCodeDraft("Explain α & #1? a+b", null).Link(CodeAssistant.River);
    Check(encoded.Query == "?prompt=" + Uri.EscapeDataString("Explain α & #1? a+b") && encoded.Fragment.Length == 0,
        "draft prompt safely encoded without repository");
    Uri? opened = null;
    Find<MenuItem>("AssistantRiver").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Wait(() => window.RiverReady.IsCompleted);
    window.OpenRiverCode = uri => { opened = uri; return Task.FromResult(true); };
    void Ask(ListBox pane) => pane.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Ask in River Code"))
        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    Ask(list);
    Wait(() => opened != null);
    string expected = "Explain the code or text at line 2 in src/MainWindow.Preview.cs.";
    Check(opened!.Scheme == "rivercode" && opened.Host == "new" &&
        opened.Query == "?prompt=" + Uri.EscapeDataString(expected) + "&repo=example%2Friver-demo", "search hit draft URI");
    window.OpenRiverCode = _ => Task.FromResult(false);
    Key(PhysicalKey.P, RawInputModifiers.Control);
    Find<TextBox>("PickerQuery").Text = ">ask in river";
    Wait(() => Find<ListBox>("PickerList").SelectedItem?.ToString() == "Ask in River Code");
    Key(PhysicalKey.Enter);
    Wait(() => window.OwnedWindows.Any(w => w.Title == "Ask in River Code"));
    var fallback = window.OwnedWindows.Single(w => w.Title == "Ask in River Code");
    Check(fallback.GetVisualDescendants().OfType<TextBox>().Single().Text == expected, "fallback prompt retains hit");
    fallback.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy prompt"))
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text == "Copied the River Code prompt.");
    var copied = window.Clipboard!.TryGetTextAsync();
    Wait(() => copied.IsCompleted);
    Check(copied.Result == expected, "confirmed fallback copies plain text");
    list.Focus();
    var previousEditor = Environment.GetEnvironmentVariable("AVAFILES_EDITOR");
    try
    {
        Environment.SetEnvironmentVariable("AVAFILES_EDITOR", "code");
        var editor = MainWindow.EditorCommand((Entry)list.SelectedItem!);
        Check(editor.ArgumentList.SequenceEqual(new[] { "--goto", source + ":2" }), "editor arguments");
        if (!OperatingSystem.IsWindows())
        {
            string stub = Path.Combine(root, "test editor");
            File.WriteAllText(stub, "#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$0.args\"\n");
            File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("AVAFILES_EDITOR", stub);
            Key(PhysicalKey.E, RawInputModifiers.Control);
            Wait(() => File.Exists(stub + ".args") && File.ReadAllLines(stub + ".args").SequenceEqual(editor.ArgumentList));
        }
    }
    finally { Environment.SetEnvironmentVariable("AVAFILES_EDITOR", previousEditor); }
    Find<CheckBox>("IncludeIgnored").IsChecked = true;
    Click("SearchButton");
    Wait(() => status.Text!.StartsWith("3 matching line"));
    Key(PhysicalKey.P, RawInputModifiers.Control);
    Find<TextBox>("PickerQuery").Text = "mw prev";
    Wait(() => Find<ListBox>("PickerList").ItemCount == 1);
    Key(PhysicalKey.Enter);
    Wait(() => list.SelectedItem is Entry { Name: "MainWindow.Preview.cs", Line: null });
    Key(PhysicalKey.P, RawInputModifiers.Control);
    Find<TextBox>("PickerQuery").Text = ">split";
    Wait(() => Find<ListBox>("PickerList").SelectedItem?.ToString() == "Split pane");
    Key(PhysicalKey.Enter);
    Wait(() => other.ItemCount == 1);
    Address("OtherAddress", dest);
    Wait(() => other.ItemCount == 0 && Find<TextBox>("OtherAddress").Text == dest);
    Find<TextBox>("OtherAddress").Text = src;
    Wait(() => !Find<StackPanel>("AcrossButtons").IsEnabled);
    Find<TextBox>("OtherAddress").Text = dest;
    Wait(() => Find<StackPanel>("AcrossButtons").IsEnabled);
    var copyHere = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy here"));
    copyHere.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => other.ItemCount == 1 && File.Exists(Path.Combine(dest, "MainWindow.Preview.cs")));
    other.SelectedIndex = 0;
    opened = null;
    window.OpenRiverCode = uri => { opened = uri; return Task.FromResult(true); };
    Ask(other);
    Wait(() => opened != null);
    Check(Uri.UnescapeDataString(opened!.Query).Contains("dest/MainWindow.Preview.cs"), "right pane draft uses its selection");
    Find<MenuItem>("AssistantAuto").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    string move = Path.Combine(src, "cut me.txt");
    File.WriteAllText(move, "cut");
    Wait(() => list.Items.OfType<Entry>().Any(e => e.FullPath == move));
    list.SelectedItems?.Clear();
    list.SelectedItem = list.Items.OfType<Entry>().Single(e => e.FullPath == move);
    list.Focus();
    Key(PhysicalKey.X, RawInputModifiers.Control);
    Wait(() => status.Text!.StartsWith("Cut 1"));
    Key(PhysicalKey.T, RawInputModifiers.Control);
    Wait(() => Find<StackPanel>("Tabs").Children.Count > 1 && status.Text!.StartsWith("2 items"));
    Address("Address", dest);
    Wait(() => list.Items.OfType<Entry>().Any(e => e.FullPath == Path.Combine(dest, "MainWindow.Preview.cs")));
    list.Focus(); Key(PhysicalKey.V, RawInputModifiers.Control);
    Wait(() => list.ItemCount == 2 && !File.Exists(move) && File.Exists(Path.Combine(dest, "cut me.txt")));
    MainWindow? spawned = null;
    var showWindow = MainWindow.ShowNewWindow;
    MainWindow.ShowNewWindow = opened => { spawned = opened; opened.Show(); };
    try
    {
        int tabCount = Find<StackPanel>("Tabs").Children.Count;
        list.Focus(); Key(PhysicalKey.N, RawInputModifiers.Control);
        Wait(() => spawned?.FindControl<TextBox>("Address")?.Text == dest);
        Check(spawned != window && Find<StackPanel>("Tabs").Children.Count == tabCount && !Directory.Exists(Path.Combine(dest, "New folder")),
            "Ctrl+N opens the active pane's folder in a new window");
    }
    finally { spawned?.Close(); MainWindow.ShowNewWindow = showWindow; }
    list.Focus(); Key(PhysicalKey.V, RawInputModifiers.Control);
    Wait(() => status.Text!.Contains("already been moved") || status.Text.Contains("no files"));
}
