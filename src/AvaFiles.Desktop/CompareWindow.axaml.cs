using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    async void CompareFiles(bool fromOther, Entry[]? items = null)
    {
        Entry[] primary = items ?? (fromOther ? OtherSelection : Selected);
        Entry[] secondary = fromOther ? Selected : OtherSelection;
        Entry[] pair = primary;
        if (primary.Length == 1 && OtherPane.IsVisible && secondary.Length == 1)
            pair = fromOther ? [secondary[0], primary[0]] : [primary[0], secondary[0]];
        if (pair.Length != 2 || pair.Any(e => e.Folder) || pair[0].FullPath == pair[1].FullPath)
        {
            Status.Text = "Select two different text files, or one in each pane, to compare.";
            return;
        }
        var viewer = new CompareWindow(pair[0], pair[1]);
        await viewer.ShowDialog(this);
    }
}

public partial class CompareWindow : Window
{
    TextComparison? comparison;
    int hunk;
    bool syncing;

    public CompareWindow() => InitializeComponent();

    internal CompareWindow(Entry left, Entry right) : this()
    {
        Title = $"Compare {left.Name} and {right.Name}";
        LeftHeader.Text = left.FullPath;
        RightHeader.Text = right.FullPath;
        ToolTip.SetTip(LeftHeader, left.FullPath);
        ToolTip.SetTip(RightHeader, right.FullPath);
        Summary.Text = "Comparing files…";
        Previous.IsEnabled = Next.IsEnabled = false;
        LoadComparisonOnOpen(left, right);
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
    }

    void LoadComparisonOnOpen(Entry left, Entry right)
    {
        var request = new CancellationTokenSource();
        Closed += (_, _) => request.Cancel();
        Opened += async (_, _) =>
        {
            try
            {
                var result = await Task.Run(() => TextComparison.Read(left, right, request.Token), request.Token);
                if (request.IsCancellationRequested) return;
                comparison = result;
                Populate(LeftText, true);
                Populate(RightText, false);
                LeftText.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(LeftText, RightText);
                RightText.TextArea.TextView.ScrollOffsetChanged += (_, _) => Sync(RightText, LeftText);
                MoveToHunk(0);
                LeftText.Focus();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            { if (!request.IsCancellationRequested) Summary.Text = ex.Message; }
        };
    }

    void Populate(TextEditor editor, bool left)
    {
        var rows = comparison!.Rows;
        editor.Options.EnableHyperlinks = editor.Options.EnableEmailHyperlinks = false;
        editor.Text = string.Join('\n', rows.Select(r => left ? r.Left : r.Right));
        var margin = new ChangeMargin(rows, left, editor, () => comparison.Hunks.Length == 0 ? -1 : comparison.Hunks[hunk]);
        editor.TextArea.LeftMargins.Add(margin);
        editor.TextArea.TextView.BackgroundRenderers.Add(margin);
    }

    void Sync(TextEditor source, TextEditor target)
    {
        if (syncing) return;
        syncing = true;
        try { target.ScrollToVerticalOffset(source.VerticalOffset); }
        finally { syncing = false; }
    }

    void MoveToHunk(int index)
    {
        if (comparison == null) return;
        int count = comparison.Hunks.Length;
        if (count == 0) { Summary.Text = "No line differences"; return; }
        hunk = Math.Clamp(index, 0, count - 1);
        Summary.Text = $"Change {hunk + 1:N0} of {count:N0}";
        Previous.IsEnabled = hunk > 0;
        Next.IsEnabled = hunk + 1 < count;
        foreach (var margin in LeftText.TextArea.LeftMargins.Concat(RightText.TextArea.LeftMargins).OfType<ChangeMargin>())
            margin.InvalidateVisual();
        int line = comparison.Hunks[hunk] + 1;
        Dispatcher.UIThread.Post(() => { if (IsVisible) { LeftText.ScrollToLine(line); RightText.ScrollToLine(line); } }, DispatcherPriority.Loaded);
    }

    void PreviousClick(object? sender, RoutedEventArgs e) => MoveToHunk(hunk - 1);
    void NextClick(object? sender, RoutedEventArgs e) => MoveToHunk(hunk + 1);
    void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.F3) { e.Handled = true; MoveToHunk(hunk + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1)); }
    }

    sealed class ChangeMargin(ComparisonRow[] rows, bool left, TextEditor editor, Func<int> activeStart) : AbstractMargin, IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;
        protected override Size MeasureOverride(Size availableSize) => new(64, 0);
        public override void Render(DrawingContext context)
        {
            if (TextView is not { VisualLinesValid: true } view) return;
            foreach (var visual in view.VisualLines)
            {
                int i = visual.FirstDocumentLine.LineNumber - 1;
                if (i >= rows.Length) continue;
                if (i == activeStart())
                    context.DrawRectangle(editor.Foreground, null, new Rect(3, visual.VisualTop - view.VerticalOffset + 2, 2, visual.Height - 4));
                var row = rows[i];
                int? number = left ? row.LeftNumber : row.RightNumber;
                if (number == null) continue;
                string marker = row.Changed ? (left ? "−" : "+") : " ";
                var label = new FormattedText($"{number} {marker}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(editor.FontFamily), editor.FontSize, editor.Foreground);
                context.DrawText(label, new Point(Bounds.Width - label.WidthIncludingTrailingWhitespace - 6, visual.VisualTop - view.VerticalOffset));
            }
        }

        public void Draw(TextView view, DrawingContext context)
        {
            if (!view.VisualLinesValid) return;
            foreach (var line in view.VisualLines)
            {
                int i = line.FirstDocumentLine.LineNumber - 1;
                if (i >= rows.Length || !rows[i].Changed) continue;
                bool empty = (left ? rows[i].Left : rows[i].Right) == null;
                using var opacity = context.PushOpacity(empty ? .05 : .16);
                context.DrawRectangle(empty ? editor.Foreground : left ? Brushes.IndianRed : Brushes.MediumSeaGreen,
                    null, new Rect(0, line.VisualTop - view.VerticalOffset, view.Bounds.Width, line.Height));
            }
        }
    }
}
