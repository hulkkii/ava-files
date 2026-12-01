using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using AvaFiles.Desktop;

var sandbox = Directory.CreateTempSubdirectory("ava-checks-");
try
{
    var root = sandbox.FullName;
    FileActions.CreateFolder(root, "Meeting notes");
    string notes = Path.Combine(root, "Meeting notes");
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
    try { FileActions.CreateFolder(root, "Meeting notes"); throw new Exception("folder collision"); }
    catch (IOException) { }
    FileActions.Transfer(Path.Combine(root, "Budget.csv"), notes, true);
    Check(!File.Exists(Path.Combine(root, "Budget.csv")) && File.Exists(Path.Combine(notes, "Budget.csv")), "move");

    AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont().SetupWithoutStarting();
    var window = new MainWindow(root);
    window.Show();
    T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
    var list = Find<ListBox>("Files");
    var status = Find<TextBlock>("Status");
    Wait(() => list.ItemCount == 2 && status.Text!.StartsWith("2 items"));
    Find<TextBox>("Query").Text = "renewal";
    Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => list.ItemCount == 2 && status.Text!.StartsWith("2 matches") && Equals(Find<Button>("SearchButton").Content, "Search"));
    list.SelectedIndex = 0;
    Wait(() => Find<TextBlock>("PreviewStatus").Text!.Contains("Line 2"));
    var code = Find<AvaloniaEdit.TextEditor>("CodeView");
    Check(code.IsReadOnly && code.ShowLineNumbers && code.SelectedText == "renewal", "matching range in read-only editor");
    Check(!Find<WrapPanel>("FilterPanel").IsVisible, "filters collapsed by default");
    if (args.Length == 1) window.CaptureRenderedFrame()!.Save(args[0], Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    Find<Button>("RevealButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => list.SelectedItem is Entry { Name: "Planning.txt", Line: null });
    var listingBeforeRefresh = list.ItemsSource;
    var selectedFile = (Entry)list.SelectedItem!;
    window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
    Wait(() => status.Text!.Contains("items   ·"));
    Check(ReferenceEquals(list.ItemsSource, listingBeforeRefresh) && ReferenceEquals(list.SelectedItem, selectedFile),
        "refresh preserves the unchanged listing and selected row");
    File.AppendAllText(selectedFile.FullPath, "\nupdated");
    Wait(() => list.SelectedItem is Entry refreshed && refreshed.FullPath == selectedFile.FullPath && refreshed.Bytes > selectedFile.Bytes);
    Find<Button>("BackButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Find<TextBox>("Address").Text == root && status.Text!.StartsWith("2 items"));
    File.WriteAllText(Path.Combine(root, "external.txt"), "external change");
    Wait(() => list.ItemCount == 3);
    File.WriteAllText(Path.Combine(root, "SearchExample.cs"), "class Example\n{\n    string a = \"alpha\";\n    string b = \"alpha\";\n}");
    Find<TextBox>("Query").Text = "alpha";
    Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => status.Text!.StartsWith("2 matches") && list.Items.OfType<Entry>().All(hit => hit.Name == "SearchExample.cs"));
    var header = list.Items.OfType<Entry>().First();
    Check(header.Group!.Hits.Count == 2 && list.Items.OfType<Entry>().Last().GroupStart == false, "related lines share one file heading");
    list.SelectedIndex = 1;
    Wait(() => code.IsVisible && code.SelectedText == "alpha");
    Find<Button>("ExpandPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(!Find<Grid>("Listing").IsVisible, "expanded source preview");
    Find<Button>("ExpandPreview").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    window.Width = 860; window.Height = 540;
    Wait(() => !Find<Border>("Inspector").IsVisible && Find<Grid>("Listing").IsVisible);
    double listWidth = list.Bounds.Width;
    var currentHit = list.SelectedItem;
    var query = Find<TextBox>("Query");
    query.Focus();
    window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
    Check(!Find<Border>("Inspector").IsVisible, "typing Space in search leaves drawer closed");
    list.ContainerFromIndex(list.SelectedIndex)!.Focus();
    window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
    Wait(() => Find<Border>("Inspector").IsVisible && code.IsVisible);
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
    Wait(() => status.Text!.StartsWith("2 matches"));
    Find<CheckBox>("UseRegex").IsChecked = true;
    Find<TextBox>("Query").Text = "[";
    Click("SearchButton");
    Wait(() => Find<Border>("ErrorBox").IsVisible);
    Check(Find<TextBlock>("QueryError").Text!.Contains("Missing ]"), "actionable regex validation");
    Click("LiteralButton");
    Wait(() => status.Text!.StartsWith("0 matches") && !Find<Border>("ErrorBox").IsVisible);
    File.WriteAllBytes(Path.Combine(root,"pixel.png"),Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAEUlEQVR4nGP8f4YBApgYYAAAIYEBz5ZbABEAAAAASUVORK5CYII="));
    Click("ExitSearch");
    Wait(()=>list.Items.OfType<Entry>().Any(item=>item.Name=="pixel.png"));
    list.SelectedItem=list.Items.OfType<Entry>().Single(item=>item.Name=="pixel.png");
    var previewToggle=Find<ToggleButton>("InspectorToggle");
    previewToggle.IsChecked=true; previewToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Wait(() => Find<ScrollViewer>("ImageScroll").IsVisible || !string.IsNullOrEmpty(Find<TextBlock>("PreviewText").Text) && Find<TextBlock>("PreviewText").Text != "Loading preview…");
    Check(Find<TextBlock>("PreviewStatus").Text!.Contains("3 × 2"), $"Image preview: {Find<TextBlock>("PreviewText").Text}");
    window.Close();
    Console.WriteLine("Passed file operations, content search, inspector, reveal and history checks.");
}
finally { sandbox.Delete(true); }

static void Check(bool success, string label)
{
    if (!success) throw new Exception(label);
}
static void Wait(Func<bool> ready)
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    do
    {
        Dispatcher.UIThread.RunJobs();
        if (ready()) return;
        Thread.Sleep(10);
    } while (timer.Elapsed < TimeSpan.FromSeconds(8));
    throw new TimeoutException("Desktop state did not settle.");
}
