using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AvaFiles.Desktop;

/// <summary>Reorders sidebar pins by dragging a pin's grip, or with Alt+Up and Alt+Down on a focused pin.</summary>
public partial class MainWindow
{
    Button? pinDragged;
    IPointer? pinPointer;
    Point pinStart;
    bool pinMoving;
    int pinInsert = -1;

    void InitializePinOrder()
    {
        Pins.AddHandler(PointerPressedEvent, PinPressed, RoutingStrategies.Tunnel);
        Pins.AddHandler(PointerMovedEvent, PinMoved, RoutingStrategies.Tunnel);
        Pins.AddHandler(PointerReleasedEvent, PinReleased, RoutingStrategies.Tunnel);
        Pins.PointerCaptureLost += (_, e) => { if (e.Pointer == pinPointer) EndPinDrag(); };
    }

    Button[] PinButtons => Pins.Children.OfType<Button>().ToArray();

    void PinPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source || !e.GetCurrentPoint(Pins).Properties.IsLeftButtonPressed) return;
        var chain = source.GetVisualAncestors().Prepend(source).TakeWhile(visual => visual != Pins).ToList();
        if (!chain.OfType<Border>().Any(border => border.Classes.Contains("pin-grip")) || chain.OfType<Button>().FirstOrDefault() is not { } button)
            return;
        // The grip belongs to the pin button. Keep the press from becoming a click that opens the folder.
        e.Handled = true;
        pinDragged = button;
        pinPointer = e.Pointer;
        pinStart = e.GetPosition(Pins);
        pinMoving = false;
        e.Pointer.Capture(Pins);
    }

    void PinMoved(object? sender, PointerEventArgs e)
    {
        if (pinDragged == null || e.Pointer != pinPointer) return;
        e.Handled = true;
        if (!e.GetCurrentPoint(Pins).Properties.IsLeftButtonPressed) { EndPinDrag(); return; }
        var point = e.GetPosition(Pins);
        if (!pinMoving && Math.Abs(point.Y - pinStart.Y) < 4) return;
        if (!pinMoving)
        {
            pinMoving = true;
            pinDragged.Classes.Add("dragging");
        }
        var buttons = PinButtons;
        int from = Array.IndexOf(buttons, pinDragged);
        int insert = buttons.Count(button => button.Bounds.Center.Y < point.Y);
        pinInsert = insert == from || insert == from + 1 ? -1 : insert;
        foreach (var button in buttons) { button.Classes.Remove("insert-before"); button.Classes.Remove("insert-after"); }
        if (pinInsert >= 0 && pinInsert < buttons.Length) buttons[pinInsert].Classes.Add("insert-before");
        else if (pinInsert == buttons.Length) buttons[^1].Classes.Add("insert-after");
    }

    void PinReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (pinDragged == null || e.Pointer != pinPointer) return;
        e.Handled = true;
        int from = Array.IndexOf(PinButtons, pinDragged), insert = pinInsert;
        EndPinDrag();
        if (from >= 0 && insert >= 0) MovePin(from, insert, focus: false);
    }

    void EndPinDrag()
    {
        foreach (var button in PinButtons) { button.Classes.Remove("insert-before"); button.Classes.Remove("insert-after"); button.Classes.Remove("dragging"); }
        var pointer = pinPointer;
        pinDragged = null;
        pinPointer = null;
        pinMoving = false;
        pinInsert = -1;
        if (pointer?.Captured == Pins) pointer.Capture(null);
    }

    /// <summary>
    /// Handles Escape during a pin drag, and Alt+Up or Alt+Down on a focused pin. Elsewhere Alt+Up opens the parent folder.
    /// </summary>
    bool PinShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && pinDragged != null) { EndPinDrag(); return e.Handled = true; }
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down)) return false;
        var buttons = PinButtons;
        int index = Array.FindIndex(buttons, button => button.IsKeyboardFocusWithin);
        if (index < 0) return false;
        int insert = e.Key == Key.Up ? index - 1 : index + 2;
        if (insert >= 0 && insert <= buttons.Length) MovePin(index, insert, focus: true);
        return e.Handled = true;
    }

    /// <summary>Moves a pin so it sits before the pin that is at <paramref name="insert"/> now, or last when it is the count.</summary>
    async void MovePin(int from, int insert, bool focus)
    {
        if (from < 0 || from >= pins.Count || insert < 0 || insert > pins.Count || insert == from || insert == from + 1) return;
        string path = pins[from];
        pins.RemoveAt(from);
        int to = insert > from ? insert - 1 : insert;
        pins.Insert(to, path);
        BuildSidebar();
        var moved = PinButtons[to];
        if (focus) moved.Focus(NavigationMethod.Directional);
        Status.Text = $"Moved {new DirectoryInfo(path).Name} to position {to + 1} of {pins.Count} pins.";
        string? next = to + 1 < pins.Count ? pins[to + 1] : null;
        // Another window may have changed the saved list, so place the pin before the same neighbor there.
        await SavePins(saved =>
        {
            if (!saved.Remove(path)) return;
            int before = next == null ? -1 : saved.IndexOf(next);
            saved.Insert(before < 0 ? saved.Count : before, path);
        });
    }
}
