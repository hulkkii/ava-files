using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    bool fitQueued, fitting;
    Entry[] PrimaryActionSelection => folderTreeActive ? FolderTreeSelection : Selected;

    void UpdateSelectionActions()
    {
        var entries = PrimaryActionSelection;
        int count = folderTreeActive ? entries.Length : Files.SelectedItems?.Count ?? 0;
        string label = folderTreeActive ? $"Preview · {count} selected" : $"{count} selected";
        SelectionBar.IsVisible = count > 0 && !entries.Any(entry => entry.IsArchiveMember);
        SelectionCount.Text = label;
        SelectedMenu.Content = $"{label} ▾";
        RenameAction.IsEnabled = entries.Length == 1;
    }

    /// <summary>Refits the command bar whenever its width or the width of its contents can change.</summary>
    void InitializeCommandBarFit()
    {
        CommandBar.SizeChanged += (_, _) => QueueCommandBarFit();
        Control[] shown = [SelectionBar, ExitSearch, SearchTools, FolderActions];
        foreach (var control in shown)
            control.PropertyChanged += (_, change) => { if (change.Property == IsVisibleProperty) QueueCommandBarFit(); };
        TextBlock[] labels = [SortLabel, FilterLabel, SelectionCount, SplitLabel];
        foreach (var label in labels)
            label.PropertyChanged += (_, change) => { if (change.Property == TextBlock.TextProperty) QueueCommandBarFit(); };
        Mode.SelectionChanged += (_, _) => QueueCommandBarFit();
    }

    void QueueCommandBarFit()
    {
        if (fitting || fitQueued) return;
        fitQueued = true;
        Dispatcher.UIThread.Post(() => { fitQueued = false; FitCommandBar(); }, DispatcherPriority.Render);
    }

    /// <summary>
    /// Drops toolbar text, least useful first, until the commands fit beside each other: the Ctrl+P hint, the sort label,
    /// the selection buttons (into one menu), then the labels of commands that keep an icon, a name and a tooltip.
    /// </summary>
    void FitCommandBar()
    {
        double width = CommandBar.Bounds.Width;
        if (width <= 0) return;
        fitting = true;
        try
        {
            for (int level = 0; ; level++)
            {
                ApplyCommandBarLevel(level);
                if (level == 5) break;
                // Cached sizes would hide the change: measure the bar afresh.
                foreach (var part in CommandBar.GetVisualDescendants().OfType<Layoutable>()) part.InvalidateMeasure();
                CommandBar.InvalidateMeasure();
                CommandBar.Measure(Size.Infinity);
                if (CommandBar.DesiredSize.Width <= width) break;
            }
            CommandBar.InvalidateMeasure();
        }
        finally { fitting = false; }
    }

    void ApplyCommandBarLevel(int level)
    {
        GoToShortcut.IsVisible = level < 1 && !SelectionBar.IsVisible;
        SortLabel.IsVisible = level < 2;
        SelectedMenu.IsVisible = level >= 3;
        SelectionActions.IsVisible = level < 3;
        GoToLabel.IsVisible = PreviewLabel.IsVisible = SplitLabel.IsVisible = level < 4;
        PasteLabel.IsVisible = CreateLabel.IsVisible = FilterLabel.IsVisible = level < 5;
    }
}
