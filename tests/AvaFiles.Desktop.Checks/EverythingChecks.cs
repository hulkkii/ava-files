using System.Buffers.Binary;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaFiles.Desktop;

static class EverythingChecks
{
    internal static void Run()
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
            Check(!optIn.IsChecked, "Everything is off by default");
            Find<TextBox>("Query").Text = Fixture.Phrase;
            Search();
            Wait(() => status.Text!.StartsWith("2 matching line"));
            Check(provider.QueryCount == 0 && !coverage.IsVisible, "no IPC before opt-in");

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
            Wait(() => pickerList.SelectedItem?.ToString() == fixture.Outside);
            Check(pickerStatus.Text!.Contains("Refine"), "indexed picker cap is visible");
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
            var displayedTextHits = results.Items.OfType<Entry>().ToArray();
            Search();
            Wait(() => provider.DocumentCanceled && status.Text!.StartsWith("Search stopped"));
            Check(results.Items.OfType<Entry>().SequenceEqual(displayedTextHits) && displayedTextHits.All(hit => hit.HasLine),
                "stop cancels the document request and keeps displayed text hits");

            provider.DocumentCanceled = provider.DocumentBlocked = false;
            Search();
            Wait(() => provider.DocumentBlocked);
            Find<ComboBox>("Mode").SelectedIndex = 1;
            Find<TextBox>("Query").Text = "Budget.pdf";
            Wait(() => provider.DocumentCanceled && status.Text!.StartsWith("1 matching item"));
            Check(results.Items.OfType<Entry>().Single() is { Name: "Budget.pdf", IsDocumentMatch: false, Line: null },
                "editing during a scan cancels the index request and replaces stale hits with the new name result");
        }
        finally { window.Close(); }

        var reopened = new MainWindow(fixture.Root, fixture.Settings, provider);
        try { Check(reopened.FindControl<MenuItem>("EverythingOption")!.IsChecked, "persisted Windows opt-in"); }
        finally { reopened.Close(); }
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
        Check(EverythingSearch.PickerQuery("foo\"|bar", false) == null, "reject quotes in literal picker terms");
        Check(EverythingSearch.PickerQuery("foo|bar", true) == "file: \"foo|bar\"", "quote operators in picker terms");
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

        internal Fixture()
        {
            Root = Directory.CreateDirectory(Path.Combine(temp.FullName, "search folder")).FullName;
            Settings = Path.Combine(temp.FullName, "settings");
            IndexedText = Path.Combine(Root, "indexed.txt");
            UnindexedText = Path.Combine(Root, "unindexed.txt");
            Document = Path.Combine(Root, "Budget.pdf");
            HiddenDocument = Path.Combine(Root, ".hidden.docx");
            Outside = Path.Combine(temp.FullName, "Remote draft.docx");
            File.WriteAllText(UnindexedText, Phrase);
            File.WriteAllText(IndexedText, $"heading\n{Phrase}");
            File.WriteAllBytes(Document, [0, 1, 2]);
            File.WriteAllBytes(HiddenDocument, [0, 1, 2]);
            File.WriteAllBytes(Outside, [0, 1, 2]);
        }

        public void Dispose() => temp.Delete(true);
    }

    private sealed class FakeIndex(Fixture fixture) : IEverythingIndex
    {
        internal bool Available = true;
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

            if (search.Contains(fixture.Root))
            {
                CandidateExpression = search;
                return Empty ? new([]) : new([fixture.IndexedText, fixture.Document, fixture.HiddenDocument, fixture.Outside], Capped);
            }

            return new([fixture.Outside], Capped: true);
        }
    }
}
