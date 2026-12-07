using System.Buffers.Binary;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class EverythingChecks
{
    internal static void Run(string? capture)
    {
        CheckWireFormat();

        using var fixture = new Fixture();
        var provider = new FakeIndex(fixture);
        var window = new MainWindow(fixture.Root, fixture.Settings, provider);
        try
        {
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            void Search() => Find<Button>("SearchButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
            var results = Find<ListBox>("Files");
            var status = Find<TextBlock>("Status");
            var coverage = Find<TextBlock>("EverythingCoverageText");
            var optIn = Find<MenuItem>("EverythingOption");

            Wait(() => results.ItemCount >= 3);
            Check(optIn.IsChecked, "Everything is on by default while it runs");
            provider.Running = false;
            Find<TextBox>("Query").Text = Fixture.Phrase;
            Search();
            Wait(() => status.Text!.StartsWith("2 matching line"));
            Check(provider.QueryCount == 0 && !coverage.IsVisible && !optIn.IsChecked,
                "without a saved choice, a stopped Everything client is left alone");
            provider.Running = true;

            optIn.IsChecked = false;
            optIn.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Search();
            Wait(() => status.Text!.StartsWith("2 matching line"));
            Check(provider.QueryCount == 0 && !coverage.IsVisible, "turning Everything off stops IPC while it runs");

            optIn.IsChecked = true;
            optIn.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Search();
            Wait(() => coverage.IsVisible && status.Text!.StartsWith("1 matching line"));
            Entry[] hits = results.Items.OfType<Entry>().ToArray();
            Check(hits[0].FullPath == fixture.IndexedText && hits[0].Line == 2,
                "indexed file yields an ordinary text hit");
            Check(hits[1] is { IsDocumentMatch: true, Line: null, Snippet: null } &&
                hits[1].FullPath == fixture.Document, "one file-level document match, filtered by scope and visibility");
            Check(status.Text!.Contains("1 document match"), "document count in search summary");
            Check(coverage.Text!.Contains("IFilters") && coverage.Text.Contains("indexed files"),
                "candidate and document coverage");
            Check(provider.ContentExpression?.Contains("content:\"alpha | <budget>\"") == true &&
                !provider.ContentExpression.Contains(fixture.HiddenDocument) && !provider.ContentExpression.Contains(fixture.Outside),
                "document query sends a quoted phrase and eligible paths only");

            // Names and contents asks the index for folders too, and a file name hit keeps its document match.
            Find<TextBox>("Query").Text = "budget";
            Search();
            Wait(() => status.Text!.StartsWith("2 matching names"));
            hits = results.Items.OfType<Entry>().ToArray();
            Check(hits.Where(hit => hit.IsNameMatch).Select(hit => hit.FullPath).ToHashSet().SetEquals([fixture.Document, fixture.NamedFolder]),
                "indexed folder names join file names, without hidden or outside folders");
            Check(provider.FolderExpression?.StartsWith("folder: ") == true && provider.FolderExpression.Contains("\"budget\""),
                "folder query narrows the reply to the search term");
            Check(hits.Any(hit => hit.IsDocumentMatch && hit.FullPath == fixture.Document), "a file name hit keeps its document match");
            Find<TextBox>("Query").Text = Fixture.Phrase;

            provider.Capped = true;
            Search();
            Wait(() => coverage.IsVisible && status.Text!.StartsWith("2 matching line"));
            hits = results.Items.OfType<Entry>().ToArray();
            Check(hits[0].FullPath == fixture.IndexedText && hits.Count(hit => hit.FullPath == fixture.IndexedText) == 1 &&
                hits.Any(hit => hit.FullPath == fixture.UnindexedText && hit.Line == 1) &&
                coverage.Text!.Contains("candidate limit"), "capped index prioritizes candidates and scans remaining files once");

            Find<TextBox>("Glob").Text = "*.TXT";
            Search();
            Wait(() => status.Text!.StartsWith("2 matching line"));
            Check(provider.CandidateExpression?.Contains("ext:TXT") == true &&
                results.Items.OfType<Entry>().All(hit => !hit.IsDocumentMatch), "folder query pushes down the extension");
            Find<TextBox>("Glob").Text = "";

            provider.Empty = true;
            Search();
            Wait(() => coverage.IsVisible && coverage.Text!.Contains("No indexed files"));
            Check(results.ItemCount == 2 && coverage.Text!.Contains("search skipped"), "empty index falls back to a text scan");
            provider.Empty = false;

            provider.Available = false;
            Search();
            Wait(() => coverage.IsVisible && coverage.Text!.Contains("unavailable"));
            Check(results.ItemCount == 2 && coverage.Text!.Contains("search skipped"), "text scan fallback");

            Key(PhysicalKey.P, RawInputModifiers.Control);
            var indexedPicker = Find<ToggleButton>("IndexedPicker");
            var pickerQuery = Find<TextBox>("PickerQuery");
            var pickerList = Find<ListBox>("PickerList");
            var pickerStatus = Find<TextBlock>("PickerStatus");
            Check(indexedPicker.IsVisible && indexedPicker.IsChecked != true, "picker opens in folder scope");
            Key(PhysicalKey.Tab);
            Key(PhysicalKey.Enter);
            Check(indexedPicker.IsChecked == true, "indexed scope is keyboard accessible");
            pickerQuery.Focus();
            pickerQuery.Text = "indexed.txt";
            Wait(() => pickerStatus.Text!.Contains("unavailable") && pickerList.ItemCount == 2);
            Check(pickerList.Items.Cast<object>().Any(item => item.ToString() == "indexed.txt"), "picker falls back to folder results");
            provider.Available = true;
            Find<CheckBox>("Hidden").IsChecked = true; // Windows temp directories can be below hidden AppData.
            pickerQuery.Text = "remote draft";
            string outsideFolder = fixture.OutsideFolder + Path.DirectorySeparatorChar;
            Wait(() => pickerList.ItemCount == 2 && pickerList.SelectedItem?.ToString() == outsideFolder);
            Check(pickerList.Items.Cast<object>().Last().ToString() == fixture.Outside, "indexed picker lists folders before files");
            Check(pickerStatus.Text!.Contains("Refine"), "indexed picker cap is visible");
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.Enter);
            Wait(() => results.SelectedItem is Entry entry && entry.FullPath == fixture.Outside);
            Find<CheckBox>("Hidden").IsChecked = false;

            Find<TextBox>("Address").Text = fixture.Root;
            Find<TextBox>("Address").Focus();
            Key(PhysicalKey.Enter);
            Wait(() => results.Items.OfType<Entry>().Any(entry => entry.FullPath == fixture.Document));
            provider.BlockDocument = true;
            Search();
            Wait(() => provider.DocumentBlocked && results.ItemCount > 0);
            CheckSearchBaseline(window, "Stop");
            if (capture != null) ViewChecks.Save(window, capture, "search-stop");
            var displayedTextHits = results.Items.OfType<Entry>().ToArray();
            Search();
            Wait(() => provider.DocumentCanceled && status.Text!.StartsWith("Search stopped"));
            Check(results.Items.OfType<Entry>().SequenceEqual(displayedTextHits) && displayedTextHits.All(hit => hit.HasLine),
                "stop cancels the document request and keeps displayed text hits");

            provider.DocumentCanceled = provider.DocumentBlocked = false;
            Search();
            Wait(() => provider.DocumentBlocked);
            Find<ComboBox>("Mode").SelectedIndex = 2;
            Find<TextBox>("Query").Text = "Budget.pdf";
            Wait(() => provider.DocumentCanceled && status.Text!.StartsWith("1 matching item"));
            Check(results.Items.OfType<Entry>().Single() is { Name: "Budget.pdf", IsDocumentMatch: false, Line: null },
                "editing during a scan cancels the index request and replaces stale hits with the new name result");
        }
        finally { window.Close(); }

        provider.Running = false;
        var reopened = new MainWindow(fixture.Root, fixture.Settings, provider);
        try { Check(reopened.FindControl<MenuItem>("EverythingOption")!.IsChecked, "persisted Windows opt-in"); }
        finally { reopened.Close(); provider.Running = true; }
        CheckOwnershipRecovery(fixture, provider, capture);
    }

    private static void CheckOwnershipRecovery(Fixture fixture, FakeIndex provider, string? capture)
    {
        GitSearchChecks.Git(fixture.Root, "init", "-q");
        File.WriteAllText(Path.Combine(fixture.Root, ".gitignore"), "wifi.txt\n");
        string target = Path.Combine(fixture.Root, "wifi.txt");
        File.WriteAllText(target, "wifi");
        var overrides = new Dictionary<string, string>
        {
            ["GIT_TEST_ASSUME_DIFFERENT_OWNER"] = "1",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture.Settings, "test-git-config")
        };
        var previous = overrides.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        foreach (var (name, value) in overrides) Environment.SetEnvironmentVariable(name, value);
        try
        {
            provider.Available = false;
            var window = new MainWindow(fixture.Root, fixture.Settings, provider);
            try
            {
                window.Show();
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
                void Click(Control control)
                {
                    var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }

                var files = Find<ListBox>("Files");
                var picker = Find<Border>("Picker");
                var pickerQuery = Find<TextBox>("PickerQuery");
                var pickerStatus = Find<TextBlock>("PickerStatus");
                var indexed = Find<ToggleButton>("IndexedPicker");
                var choices = Find<ListBox>("PickerList");
                var includeIgnored = Find<CheckBox>("IncludeIgnored");
                const string recovery = "Search including ignored files";
                Wait(() => files.Items.OfType<Entry>().Any(entry => entry.FullPath == target));
                Key(PhysicalKey.P, RawInputModifiers.Control);
                Wait(() => indexed.Bounds.Width > 0);
                Click(indexed);
                pickerQuery.Focus();
                pickerQuery.Text = "wifi.txt";
                Wait(() => choices.SelectedItem?.ToString() == recovery);
                Check(pickerStatus.Text == "Everything is unavailable · Git blocked access to “search folder” because another account owns the repository.",
                    "indexed fallback reports both failures without Git stderr");
                if (capture != null) ViewChecks.Save(window, capture, "picker-git-ownership");
                Key(PhysicalKey.Enter);
                Wait(() => choices.SelectedItem?.ToString() == "wifi.txt");
                Check(indexed.IsChecked == false && pickerStatus.Text!.Contains("Includes ignored files") &&
                    includeIgnored.IsChecked == false && pickerQuery.IsKeyboardFocusWithin, "retry uses this picker session and keeps typing focus");
                Key(PhysicalKey.Enter);
                Wait(() => !picker.IsVisible && files.SelectedItem is Entry entry && entry.FullPath == target);
                Check(files.IsKeyboardFocusWithin, "choosing a recovered file returns focus to the file list");

                window.Width = 860;
                Wait(() => window.Bounds.Width == 860);
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Click(Find<Button>("GoToButton"));
                Wait(() => choices.ContainerFromIndex(0) is { Bounds.Width: > 0 } && choices.SelectedItem?.ToString() == recovery);
                if (capture != null) ViewChecks.Save(window, capture, "picker-git-ownership-compact");
                var retry = (Control)choices.ContainerFromIndex(0)!;
                Click(retry);
                Click(retry);
                Wait(() => pickerStatus.Text!.Contains("Includes ignored files"));
                Key(PhysicalKey.Escape);
                Check(!picker.IsVisible && includeIgnored.IsChecked == false, "closing the picker clears its include-ignored option");

                Find<ComboBox>("Mode").SelectedIndex = 2;
                var query = Find<TextBox>("Query");
                query.Focus();
                query.Text = "wifi";
                var search = Find<Button>("SearchButton");
                Wait(() => search.IsVisible && search.Bounds.Width > 0);
                Click(search);
                var recover = Find<Button>("RecoverButton");
                Wait(() => recover.IsVisible && recover.Bounds.Width > 0);
                Check(Find<TextBlock>("EmptyMessage").Text == "Git blocked access to “search folder” because another account owns the repository." &&
                    files.ItemCount == 0 && !Find<StackPanel>("SelectionBar").IsVisible && Equals(recover.Content, "Include ignored files"),
                    "main search explains the Git block and offers a retry");
                CheckSearchBaseline(window, "Search");
                if (capture != null) ViewChecks.Save(window, capture, "search-git-ownership");
                Click(recover);
                Wait(() => files.Items.OfType<Entry>().Any(entry => entry.FullPath == target) && !recover.IsVisible);
                Check(includeIgnored.IsChecked == true && query.IsKeyboardFocusWithin,
                    "main search retry uses the visible Include ignored files filter and returns focus to the query");
            }
            finally { window.Close(); }
        }
        finally
        {
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static void CheckSearchBaseline(MainWindow window, string label)
    {
        Dispatcher.UIThread.RunJobs();
        var query = window.FindControl<TextBox>("Query")!.GetVisualDescendants().OfType<TextPresenter>().Single();
        var button = window.FindControl<Button>("SearchButton")!.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == label);
        double queryBaseline = query.TranslatePoint(default, window)!.Value.Y + query.TextLayout.TextLines[0].Baseline;
        double buttonBaseline = button.TranslatePoint(default, window)!.Value.Y + button.TextLayout.TextLines[0].Baseline;
        Check(Math.Abs(queryBaseline - buttonBaseline) <= 1, $"{label} aligns with the query baseline ({queryBaseline}, {buttonBaseline})");
    }

    private static void CheckWireFormat()
    {
        const string search = "file: \"Σ notes\"";
        var request = EverythingIpc.EncodeQuery(17, 29, search, 100);
        Check(BinaryPrimitives.ReadUInt32LittleEndian(request) == 17 &&
            BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(4)) == 29 &&
            BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(16)) == 100 &&
            BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(20)) == 4 &&
            Encoding.Unicode.GetString(request.AsSpan(28)) == search + "\0", "Unicode QUERY2 layout");

        const string path = @"C:\Α\Report.pdf";
        var reply = new byte[32 + (path.Length + 1) * sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(reply, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(24), 28);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(28), (uint)path.Length);
        Encoding.Unicode.GetBytes(path, reply.AsSpan(32));
        var parsed = EverythingIpc.DecodeReply(reply, 1);
        Check(parsed.Capped && parsed.Paths.SequenceEqual([path]), "Unicode LIST2 layout and total count");
        Check(EverythingIpc.DecodeReply(reply.AsSpan(0, reply.Length - 1), 1).Error != null, "reject truncated reply");
        Check(EverythingIpc.DecodeReply(reply, 0).Error != null, "reject replies above the requested cap");
        Check(EverythingSearch.PickerQuery("foo\"|bar") == null, "reject quotes in literal picker terms");
        Check(EverythingSearch.PickerQuery("foo|bar") == "file: \"foo|bar\"", "quote operators in picker terms");
        Check(EverythingSearch.PickerQuery("site", folders: true) == "folder: \"site\"", "picker folder query");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
    }

    private static void Wait(Func<bool> ready, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string? condition = null)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            if (ready()) return;
            Thread.Sleep(10);
        } while (timer.Elapsed < TimeSpan.FromSeconds(8));
        throw new TimeoutException($"Everything state did not settle: {condition}");
    }

    private sealed class Fixture : IDisposable
    {
        internal const string Phrase = "alpha | <budget>";
        private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("ava-everything-");
        internal string Root { get; }
        internal string Settings { get; }
        internal string IndexedText { get; }
        internal string UnindexedText { get; }
        internal string Document { get; }
        internal string HiddenDocument { get; }
        internal string Outside { get; }
        internal string OutsideFolder { get; }
        internal string NamedFolder { get; }
        internal string HiddenFolder { get; }

        internal Fixture()
        {
            Root = Directory.CreateDirectory(Path.Combine(temp.FullName, "search folder")).FullName;
            Settings = Path.Combine(temp.FullName, "settings");
            IndexedText = Path.Combine(Root, "indexed.txt");
            UnindexedText = Path.Combine(Root, "unindexed.txt");
            Document = Path.Combine(Root, "Budget.pdf");
            HiddenDocument = Path.Combine(Root, ".hidden.docx");
            Outside = Path.Combine(temp.FullName, "Remote draft.docx");
            OutsideFolder = Directory.CreateDirectory(Path.Combine(temp.FullName, "Remote draft notes")).FullName;
            NamedFolder = Directory.CreateDirectory(Path.Combine(Root, "Budget plans")).FullName;
            HiddenFolder = Directory.CreateDirectory(Path.Combine(Root, ".budget cache")).FullName;
            File.WriteAllText(UnindexedText, Phrase);
            File.WriteAllText(IndexedText, $"heading\n{Phrase}");
            File.WriteAllBytes(Document, [0, 1, 2]);
            File.WriteAllBytes(HiddenDocument, [0, 1, 2]);
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(HiddenDocument, FileAttributes.Hidden);
                File.SetAttributes(HiddenFolder, FileAttributes.Hidden);
            }
            File.WriteAllBytes(Outside, [0, 1, 2]);
        }

        public void Dispose() => temp.Delete(true);
    }

    private sealed class FakeIndex(Fixture fixture) : IEverythingIndex
    {
        internal bool Available = true;
        internal bool Running = true;
        internal string? FolderExpression;
        public bool IsRunning => Running;
        internal bool Capped;
        internal bool Empty;
        internal string? CandidateExpression;
        internal string? ContentExpression;
        internal int QueryCount;
        internal bool BlockDocument;
        internal volatile bool DocumentBlocked;
        internal volatile bool DocumentCanceled;

        public EverythingReply Query(string search, int maxResults, TimeSpan timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref QueryCount);
            if (!Available) return EverythingReply.Unavailable("Everything is unavailable");
            if (search.Contains("content:"))
            {
                ContentExpression = search;
                if (BlockDocument)
                {
                    DocumentBlocked = true;
                    token.WaitHandle.WaitOne(timeout);
                    DocumentCanceled = token.IsCancellationRequested;
                    token.ThrowIfCancellationRequested();
                }
                return new([fixture.Document, fixture.HiddenDocument, fixture.Outside]);
            }

            if (search.StartsWith("folder:") && search.Contains(fixture.Root))
            {
                FolderExpression = search;
                return new([fixture.NamedFolder, fixture.HiddenFolder, fixture.OutsideFolder]);
            }

            if (search.Contains(fixture.Root))
            {
                CandidateExpression = search;
                return Empty ? new([]) : new([fixture.IndexedText, fixture.Document, fixture.HiddenDocument, fixture.Outside], Capped);
            }

            return search.StartsWith("folder:") ? new([fixture.OutsideFolder, fixture.Outside])
                : new([fixture.Outside, fixture.OutsideFolder], Capped: true);
        }
    }
}
