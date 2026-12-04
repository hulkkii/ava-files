using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    sealed record FileColumnWidths(double? Name = null, double Size = 92, double Modified = 130, double Type = 88);

    const double MinNameColumn = 96;
    const double MinTypeColumn = 60;
    const double MinSizeColumn = 54;
    const double MinModifiedColumn = 88;
    const double MaxFileColumn = 4096;
    static readonly Geometry SortAscending = Geometry.Parse("M1,6 L4.5,2.5 L8,6");
    static readonly Geometry SortDescending = Geometry.Parse("M1,2.5 L4.5,6 L8,2.5");
    FileColumnWidths fileColumnWidths = new();
    string FileColumnWidthsPath => Path.Combine(Path.GetDirectoryName(settings)!, "file-column-widths.json");

    void InitializeFileColumns()
    {
        try
        {
            if (File.Exists(FileColumnWidthsPath))
                fileColumnWidths = JsonSerializer.Deserialize<FileColumnWidths>(File.ReadAllText(FileColumnWidthsPath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }

        Listing.SizeChanged += (_, _) => LayoutFileColumns();
        Files.AddHandler(ScrollViewer.ScrollChangedEvent, FileRowsScrolled);
        Files.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemCountProperty)
                FileHeaderScroller.HorizontalScrollBarVisibility = Files.ItemCount == 0 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        };
        FileHeaderScroller.ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta.X != 0 && Files.Scroll is ScrollViewer scroll)
                scroll.Offset = new(FileHeaderScroller.Offset.X, scroll.Offset.Y);
        };
        BindGrip(NameColumnGrip, 0);
        BindGrip(TypeColumnGrip, 1);
        BindGrip(SizeColumnGrip, 2);
        BindGrip(ModifiedColumnGrip, 3);
        UpdateFileSortIndicator();

        void BindGrip(Border grip, int column) =>
            EnableResize(grip, () => BrowseHeader.ColumnDefinitions[column].ActualWidth,
                width => ResizeFileColumn(column, width), SaveFileColumnWidths);
    }

    void LayoutFileColumns()
    {
        double viewport = Files.Scroll is ScrollViewer { Viewport.Width: > 0 } scroll ? scroll.Viewport.Width : Listing.Bounds.Width;
        double space = viewport - BrowseHeader.Margin.Left - BrowseHeader.Margin.Right;
        double modified = Math.Clamp(fileColumnWidths.Modified, MinModifiedColumn, MaxFileColumn);
        double size = Math.Clamp(fileColumnWidths.Size, MinSizeColumn, MaxFileColumn);
        double type = Math.Clamp(fileColumnWidths.Type, MinTypeColumn, MaxFileColumn);
        double name = Math.Clamp(fileColumnWidths.Name ?? space - type - size - modified, MinNameColumn, MaxFileColumn);

        SetWidth("FileNameColumnWidth", name);
        SetWidth("FileTypeColumnWidth", type);
        SetWidth("FileSizeColumnWidth", size);
        SetWidth("FileModifiedColumnWidth", modified);

        void SetWidth(string key, double width)
        {
            var value = new GridLength(width);
            if (!Resources.TryGetValue(key, out var current) || !value.Equals(current)) Resources[key] = value;
        }
    }

    void FileRowsScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer scroll || scroll != Files.Scroll) return;
        if (e.ViewportDelta.X != 0)
        {
            FileHeaderScroller.Margin = new(0, 0, Math.Max(0, Files.Bounds.Width - scroll.Viewport.Width), 0);
            LayoutFileColumns();
        }
        FileHeaderScroller.Offset = new(scroll.Offset.X, 0);
    }

    void ShowFileColumns(bool visible)
    {
        BrowseHeader.IsVisible = visible;
        ScrollViewer.SetHorizontalScrollBarVisibility(Files, visible ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
    }

    void ResizeFileColumn(int column, double requestedWidth)
    {
        var columns = BrowseHeader.ColumnDefinitions;
        double minimum = column switch
        {
            0 => MinNameColumn,
            1 => MinTypeColumn,
            2 => MinSizeColumn,
            _ => MinModifiedColumn
        };
        double width = Math.Clamp(requestedWidth, minimum, MaxFileColumn);
        if (width == columns[column].ActualWidth) return;
        // Keep the neighbouring edges in place while resizing a column from the default layout.
        double name = fileColumnWidths.Name ?? columns[0].ActualWidth;
        fileColumnWidths = column switch
        {
            0 => fileColumnWidths with { Name = width },
            1 => fileColumnWidths with { Name = name, Type = width },
            2 => fileColumnWidths with { Name = name, Size = width },
            _ => fileColumnWidths with { Name = name, Modified = width }
        };
        LayoutFileColumns();
    }

    void SaveFileColumnWidths()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(FileColumnWidthsPath, JsonSerializer.Serialize(fileColumnWidths));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void UpdateFileSortIndicator()
    {
        UpdateSortButton();
        SetIndicator(NameColumn, NameSort, "Name", view.Order == 0);
        SetIndicator(TypeColumn, TypeSort, "Type", view.Order == 1);
        SetIndicator(SizeColumn, SizeSort, "Size", view.Order == 2);
        SetIndicator(ModifiedColumn, ModifiedSort, "Modified", view.Order == 3);

        void SetIndicator(Button button, ShapePath indicator, string label, bool active)
        {
            indicator.IsVisible = active;
            if (active) indicator.Data = view.Descending ? SortDescending : SortAscending;
            AutomationProperties.SetName(button, active ? $"{label}, {(view.Descending ? "descending" : "ascending")}" : label);
        }
    }
}
