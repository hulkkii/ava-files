using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaFiles.Core;
using AvaFiles.Desktop;

// Run in Release. The temporary corpus is deterministic and removed after each run.
var root = Directory.CreateTempSubdirectory("ava-perf-");
try
{
    var source = root.CreateSubdirectory("source").FullName;
    var logs = root.CreateSubdirectory("logs").FullName;
    var dense = root.CreateSubdirectory("dense").FullName;
    string line = "public static string Normalize(string input) => input.Trim().ToLowerInvariant();\n";
    string body = string.Concat(Enumerable.Repeat(line, 50));
    for (int i = 0; i < 6000; i++)
        File.WriteAllText(Path.Combine(source, $"File{i:D5}.cs"), body + (i % 100 == 0 ? "// needle\n" : ""));
    using (var writer = File.CreateText(Path.Combine(logs, "app.log")))
        for (int i = 0; i < 1200000; i++) writer.Write(i % 10000 == 0 ? "needle\n" : line);
    File.WriteAllText(Path.Combine(dense, "matches.txt"), string.Concat(Enumerable.Repeat("a needle in a line\n", 12000)));

    Measure("File name, 6k files", () => Count(source, "File000", false), 100);
    Measure("Contents, 6k files", () => Count(source, "needle", true), 60);
    Measure("Large log, literal", () => Count(logs, "needle", true), 120);
    Measure("Large log, regex", () => Count(logs, "^need.e$", true, true), 120);
    AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont().SetupWithoutStarting();
    var settings = root.CreateSubdirectory("settings").FullName;
    // Assistant discovery can leave a CLI using the benchmark folder as its working directory.
    File.WriteAllText(Path.Combine(settings, "coding-assistant.txt"), "disabled");
    var window = new MainWindow(source, settings);
    window.Show();
    var files = window.FindControl<ListBox>("Files")!;
    var status = window.FindControl<TextBlock>("Status")!;
    Wait(() => files.ItemCount == 6000);
    Measure("Browse 6k files (UI refresh)", () =>
    {
        window.FindControl<Button>("ExitSearch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => files.ItemCount == 6000 && status.Text!.StartsWith($"{6000:N0} items"));
        return files.ItemCount;
    }, 6000);
    window.Close();

    window = new MainWindow(dense, settings);
    window.Show();
    files = window.FindControl<ListBox>("Files")!;
    status = window.FindControl<TextBlock>("Status")!;
    Wait(() => files.ItemCount == 1);
    window.FindControl<TextBox>("Query")!.Text = "needle";
    Measure("10k hits (UI search)", () =>
    {
        window.FindControl<Button>("SearchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(() => status.Text!.StartsWith("Showing the first"));
        return files.ItemCount;
    }, 10000);
    window.Close();

    var preview = root.CreateSubdirectory("preview").FullName;
    string code = string.Concat(Enumerable.Repeat(line, 600));
    File.WriteAllText(Path.Combine(preview, "A.cs"), "// A\n" + code);
    File.WriteAllText(Path.Combine(preview, "B.cs"), "// B\n" + code);
    window = new MainWindow(preview, settings);
    window.Show();
    files = window.FindControl<ListBox>("Files")!;
    var editor = window.FindControl<AvaloniaEdit.TextEditor>("CodeView")!;
    Wait(() => files.ItemCount == 2);
    var toggle = window.FindControl<ToggleButton>("InspectorToggle")!;
    toggle.IsChecked = true;
    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    // RunJobs can drain unrelated layout and asynchronous tokenization callbacks. Timestamp
    // the actual preview-ready notification, then verify the editor contains the requested file.
    var previewTimer = new Stopwatch();
    double readyMs = 0;
    window.FindControl<TextBlock>("PreviewStatus")!.PropertyChanged += (_, change) =>
    {
        if (change.Property == TextBlock.TextProperty && change.NewValue is string message && message.Contains("read-only"))
            readyMs = previewTimer.Elapsed.TotalMilliseconds;
    };
    Measure("Source preview ready (UI)", () =>
    {
        readyMs = 0;
        previewTimer.Restart();
        files.SelectedIndex = files.SelectedIndex == 0 ? 1 : 0;
        string marker = files.SelectedIndex == 0 ? "// A" : "// B";
        Wait(() => editor.IsVisible && editor.Document.GetText(0, 4) == marker);
        return editor.Document.LineCount;
    }, 602, () => readyMs > 0 ? readyMs : throw new InvalidOperationException("Missing preview notification"));
    window.Close();
}
finally { root.Delete(true); }

static int Count(string root, string query, bool contents, bool regex = false) =>
    SearchService.Run(new SearchOptions(root, query, contents, Regex: regex, LargeFiles: true), default).Count();

static void Measure(string name, Func<int> run, int expected, Func<double>? elapsed = null)
{
    var times = new List<double>();
    for (int i = 0; i < 9; i++)
    {
        var clock = Stopwatch.StartNew();
        int result = run();
        clock.Stop();
        if (result != expected) throw new InvalidOperationException($"{name}: expected {expected}, got {result}");
        if (i >= 2) times.Add(elapsed?.Invoke() ?? clock.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    Console.WriteLine($"{name,-30} {times[3],8:F1} ms   range {times[0]:F1}–{times[^1]:F1}");
}

static void Wait(Func<bool> ready)
{
    var clock = Stopwatch.StartNew();
    do
    {
        Dispatcher.UIThread.RunJobs();
        if (ready()) return;
        Thread.Sleep(1);
    } while (clock.Elapsed < TimeSpan.FromSeconds(45));
    throw new TimeoutException("Desktop benchmark did not complete.");
}
