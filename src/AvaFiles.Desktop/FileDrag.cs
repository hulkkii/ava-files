using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AvaFiles.Desktop;

/// <summary>
/// Starts a file drag when the pointer presses a row's name or icon and moves past the drag threshold, as in Explorer.
/// Presses elsewhere in the pane stay with <see cref="FileSelectionRectangle"/>.
/// </summary>
internal sealed class FileDrag
{
    /// <summary>Carries the dragged paths inside this process, next to the platform file items other apps read.</summary>
    internal static readonly DataFormat<string> PathFormat = DataFormat.CreateInProcessFormat<string>("avafiles-drag-path");
    const double Threshold = 4;
    readonly ListBox list;
    readonly Func<Entry[], Task<IDataTransfer?>> package;
    readonly Action<ListBox, Entry> rename;
    PointerPressedEventArgs? press;
    Entry? pressed;
    Point start;
    bool collapse, dragging, renameOnRelease;

    /// <summary>Runs the platform drag. Desktop checks replace it because the headless platform has no drag source.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> Run { get; set; } = DragDrop.DoDragDropAsync;

    public FileDrag(ListBox list, Func<Entry[], Task<IDataTransfer?>> package, Action<ListBox, Entry> rename)
    {
        this.list = list;
        this.package = package;
        this.rename = rename;
        list.AddHandler(InputElement.PointerPressedEvent, Press, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, Move, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, Release, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.PointerCaptureLost += (_, _) => { if (!dragging) Reset(); };
    }

    void Press(object? sender, PointerPressedEventArgs e)
    {
        if (dragging) return;
        Reset();
        if (e.Pointer.Type != PointerType.Mouse || e.Source is not Visual source ||
            e.GetCurrentPoint(list).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;
        var chain = source.GetVisualAncestors().Prepend(source).TakeWhile(visual => visual != list).ToList();
        if (chain.OfType<ListBoxItem>().FirstOrDefault() is not { DataContext: Entry { IsHeading: false } entry } row) return;
        // Only the name and icon pick a row up. The rest of the row starts the selection rectangle.
        if (!chain.TakeWhile(visual => visual != row).Any(visual => visual is IconElement || visual is TextBlock { Text: var text } && text == entry.Name))
            return;
        press = e;
        pressed = entry;
        start = e.GetPosition(list);
        renameOnRelease = e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None &&
            row.IsSelected && list.Selection.Count == 1 && !entry.IsArchiveMember && (!entry.IsRemote || entry.Folder) &&
            source is TextBlock label && label.Classes.Contains("file-name");
        // Explorer keeps a multiple selection on press so the whole selection can be dragged. A click without a drag
        // still selects only that row when the button is released.
        if (e.KeyModifiers == KeyModifiers.None && row.IsSelected && list.Selection.Count > 1)
        {
            collapse = true;
            list.Focus();
            e.Handled = true;
        }
    }

    void Move(object? sender, PointerEventArgs e)
    {
        if (press == null || dragging || e.Pointer != press.Pointer) return;
        if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) { Reset(); return; }
        var point = e.GetPosition(list);
        if (Math.Abs(point.X - start.X) < Threshold && Math.Abs(point.Y - start.Y) < Threshold) return;
        e.Handled = true;
        Begin();
    }

    void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (press == null || dragging || e.Pointer != press.Pointer) return;
        if (collapse && pressed != null) list.SelectedItem = pressed;
        if (renameOnRelease && pressed != null && e.InitialPressMouseButton == MouseButton.Left) rename(list, pressed);
        Reset();
    }

    async void Begin()
    {
        var args = press!;
        var entry = pressed!;
        dragging = true;
        try
        {
            var selected = list.SelectedItems?.OfType<Entry>().DistinctBy(item => item.FullPath).ToArray() ?? [];
            Entry[] entries = selected.Any(item => item.FullPath == entry.FullPath) ? selected : [entry];
            if (await package(entries) is not { } data) return;
            await Run(args, data, entry.IsRemote ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Move);
        }
        catch (Exception) { } // A platform without a drag source leaves the files where they are.
        finally
        {
            dragging = false;
            Reset();
        }
    }

    void Reset()
    {
        press = null;
        pressed = null;
        collapse = false;
        renameOnRelease = false;
    }
}
