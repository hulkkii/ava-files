using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvaFiles.Desktop;

internal sealed class FileSelectionRectangle
{
    const double DragThreshold = 4;
    const double ScrollEdge = 16;
    readonly ListBox list;
    readonly Border outline = new() { Classes = { "selection-rectangle" }, IsVisible = false };
    readonly DispatcherTimer scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    IPointer? pointer;
    ScrollViewer? scroll;
    ScrollContentPresenter? viewport;
    Point start, cursor;
    Vector startOffset;
    (int First, int Last) startRows;
    (int First, int Last)? previousRange;
    HashSet<int> original = [];
    bool add, toggle, onRow;

    public FileSelectionRectangle(ListBox list, Canvas overlay)
    {
        this.list = list;
        overlay.Children.Add(outline);
        list.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, Move, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, e) => { if (e.Source == list && pointer == e.Pointer) Stop(); };
        list.DetachedFromVisualTree += (_, _) => Stop();
        list.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty || e.Property == ItemsControl.ItemCountProperty) Stop();
        };
        scrollTimer.Tick += (_, _) => ScrollAtEdge();
    }

    public bool Cancel()
    {
        if (pointer == null) return false;
        if (outline.IsVisible) SetSelection(original);
        Stop();
        return true;
    }

    void Press(object? sender, PointerPressedEventArgs e)
    {
        if (pointer != null || e.Pointer.Type != PointerType.Mouse || list.ItemCount == 0 ||
            e.GetCurrentPoint(list).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.Source is not Visual source || list.Scroll is not ScrollViewer viewer ||
            viewer.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault() is not { } presenter)
            return;

        // Keep ordinary clicks on file text, icons, and controls on Avalonia's selection path.
        if (source.GetVisualAncestors().Prepend(source).TakeWhile(visual => visual != list)
            .Any(visual => visual is TextBlock or TextBox or IconElement or Button or ScrollBar))
            return;
        start = cursor = e.GetPosition(list);
        if (!Viewport(presenter).Contains(start)) return;

        scroll = viewer;
        viewport = presenter;
        startOffset = viewer.Offset;
        startRows = RowsAt(start.Y, Viewport(presenter));
        original = list.Selection.SelectedIndexes.ToHashSet();
        toggle = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        add = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        pointer = e.Pointer;
        // A press on a row's blank space selects that row like any click. The rectangle starts only if the pointer drags.
        onRow = source.GetVisualAncestors().Prepend(source).TakeWhile(visual => visual != list).Any(visual => visual is ListBoxItem);
        if (onRow) return;
        pointer.Capture(list);
        list.Focus();
        e.Handled = true;
    }

    void Move(object? sender, PointerEventArgs e)
    {
        if (pointer != e.Pointer) return;
        // The release can reach another control after a row press. Never select with the button up.
        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) { Stop(); return; }
        cursor = e.GetPosition(list);
        if (outline.IsVisible || Math.Abs(cursor.X - start.X) >= DragThreshold || Math.Abs(cursor.Y - start.Y) >= DragThreshold)
        {
            if (!outline.IsVisible)
            {
                if (onRow)
                {
                    pointer.Capture(list);
                    list.Focus();
                }
                outline.IsVisible = true;
                scrollTimer.Start();
            }
            Update();
        }
        e.Handled = true;
    }

    void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        if (onRow && !outline.IsVisible)
        {
            // The row already handled the click. Leave the release to it.
            Stop();
            return;
        }
        if (outline.IsVisible)
        {
            cursor = e.GetPosition(list);
            Update();
        }
        else if (!add && !toggle) list.Selection.Clear();
        Stop();
        e.Handled = true;
    }

    void Stop()
    {
        if (pointer == null) return;
        var ending = pointer;
        pointer = null;
        scrollTimer.Stop();
        outline.IsVisible = false;
        previousRange = null;
        original.Clear();
        if (ending.Captured == list) ending.Capture(null);
    }

    Rect Viewport(ScrollContentPresenter presenter) =>
        new(presenter.TranslatePoint(default, list) ?? default, presenter.Bounds.Size);

    // Keep the anchor as row indexes so it survives virtualization when the viewport scrolls away.
    (int First, int Last) RowsAt(double y, Rect visible)
    {
        int first = list.ItemCount, last = -1;
        foreach (var row in list.GetRealizedContainers())
        {
            int index = list.IndexFromContainer(row);
            if (index < 0 || row.TranslatePoint(default, list) is not { } point) continue;
            double bottom = point.Y + row.Bounds.Height;
            if (bottom <= visible.Top || point.Y >= visible.Bottom) continue;
            if (bottom > y) first = Math.Min(first, index);
            if (point.Y < y) last = Math.Max(last, index);
        }
        return (first, last);
    }

    void Update()
    {
        var visible = Viewport(viewport!);
        var anchor = start - (scroll!.Offset - startOffset);
        var end = Clamp(cursor, visible);
        var corner = Clamp(anchor, visible);
        Canvas.SetLeft(outline, Math.Min(corner.X, end.X));
        Canvas.SetTop(outline, Math.Min(corner.Y, end.Y));
        outline.Width = Math.Max(1, Math.Abs(corner.X - end.X));
        outline.Height = Math.Max(1, Math.Abs(corner.Y - end.Y));

        var endRows = RowsAt(end.Y, visible);
        var range = end.Y >= anchor.Y ? (startRows.First, endRows.Last) : (endRows.First, startRows.Last);
        if (range == previousRange) return;
        previousRange = range;
        HashSet<int> selected = add || toggle ? new(original) : [];
        for (int i = range.Item1; i <= range.Item2; i++)
            if (!selected.Add(i) && toggle) selected.Remove(i);
        SetSelection(selected);
    }

    static Point Clamp(Point point, Rect rect) =>
        new(Math.Clamp(point.X, rect.Left, rect.Right), Math.Clamp(point.Y, rect.Top, rect.Bottom));

    void ScrollAtEdge()
    {
        if (!list.IsEffectivelyVisible || !list.IsEffectivelyEnabled) { Stop(); return; }
        var visible = Viewport(viewport!);
        double delta = cursor.Y < visible.Top + ScrollEdge ? cursor.Y - visible.Top - ScrollEdge :
            Math.Max(0, cursor.Y - visible.Bottom + ScrollEdge);
        var viewer = scroll!;
        double offset = Math.Clamp(viewer.Offset.Y + Math.Clamp(delta, -60, 60), 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height));
        if (offset == viewer.Offset.Y) return;
        viewer.Offset = new(viewer.Offset.X, offset);
        list.UpdateLayout();
        Update();
    }

    void SetSelection(HashSet<int> selected)
    {
        var selection = list.Selection;
        var previous = selection.SelectedIndexes.ToArray();
        selection.BeginBatchUpdate();
        try
        {
            foreach (int index in previous)
                if (!selected.Contains(index)) selection.Deselect(index);
            foreach (int index in selected.Order())
                if (!selection.IsSelected(index)) selection.Select(index);
        }
        finally { selection.EndBatchUpdate(); }
    }
}
