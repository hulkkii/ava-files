using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    sealed record PaneWidths(double Sidebar = 180, double? Preview = null);
    PaneWidths widths = new();
    string WidthsFile => Path.Combine(Path.GetDirectoryName(settings)!, "pane-widths.json");

    void InitializePaneSizing()
    {
        try
        {
            if (File.Exists(WidthsFile))
                widths = JsonSerializer.Deserialize<PaneWidths>(File.ReadAllText(WidthsFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        EnableResize(SidebarGrip, Sidebar);
        EnableResize(PreviewGrip, Inspector);
    }

    void LayoutPaneWidths(bool overlay)
    {
        double width = Math.Max(MinWidth, Bounds.Width);
        Sidebar.Width = Math.Clamp(widths.Sidebar, 128, Math.Min(480, width - 580));
        double available = width - (Sidebar.IsVisible ? Sidebar.Width : 0);
        if (overlay && OtherPane.IsVisible) available /= 1 + Workspace.ColumnDefinitions[2].Width.Value;
        double maxPreview = Math.Max(240, available - (overlay ? 100 : 340));
        Inspector.Width = expanded ? double.NaN :
            Math.Clamp(widths.Preview ?? Math.Clamp(width * .35, 310, 640), 240, maxPreview);
        PreviewAskRiverCode.Content = Inspector.Width < 330 ? "Ask" : "Ask in River Code";
        PreviewGrip.IsVisible = !expanded;
    }

    void EnableResize(Border grip, Border pane)
    {
        bool sidebar = pane == Sidebar;
        void Resize(double width)
        {
            // Persist the displayed size when a drag crosses a layout limit.
            widths = sidebar ? widths with { Sidebar = width } : widths with { Preview = width };
            LayoutPaneWidths((compactLayout || OtherPane.IsVisible) && !expanded);
            widths = sidebar ? widths with { Sidebar = pane.Width } : widths with { Preview = pane.Width };
        }
        void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
                File.WriteAllText(WidthsFile, JsonSerializer.Serialize(widths));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        }
        EnableResize(grip, () => pane.Width, Resize, Save, sidebar);
    }

    void EnableResize(Border grip, Func<double> currentWidth, Action<double> resize, Action save, bool growRight = true)
    {
        IPointer? dragging = null;
        double startX = 0, startWidth = 0;
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            grip.Focus();
            dragging = e.Pointer;
            startX = e.GetPosition(this).X;
            startWidth = currentWidth();
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (dragging != e.Pointer) return;
            double delta = e.GetPosition(this).X - startX;
            resize(startWidth + (growRight ? delta : -delta));
            e.Handled = true;
        };
        grip.PointerReleased += (_, e) =>
        {
            if (dragging != e.Pointer) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        grip.PointerCaptureLost += (_, _) => { if (dragging != null) { dragging = null; save(); } };
        grip.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
            resize(currentWidth() + ((e.Key == Key.Right) == growRight ? 16 : -16));
            save();
            e.Handled = true;
        };
    }

    ListBox? typingList;
    string namePrefix = "";
    readonly Stopwatch typingIdle = new();
    bool HasPrefix(ListBox list) => typingList == list && namePrefix.Length > 0 && typingIdle.ElapsedMilliseconds < 1000;

    void EnableNameNavigation(ListBox list)
    {
        void Reset()
        {
            if (typingList == list) namePrefix = "";
        }
        list.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty ||
                (e.Property == IsKeyboardFocusWithinProperty && !list.IsKeyboardFocusWithin)) Reset();
        };
        list.AddHandler(PointerPressedEvent, (_, _) => Reset(), RoutingStrategies.Tunnel);
        list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.Enter or Key.Escape) Reset();
        }, RoutingStrategies.Tunnel);
        list.AddHandler(TextInputEvent, (_, e) =>
        {
            if (renameEditor != null || !list.IsKeyboardFocusWithin || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl)) return;
            SelectByPrefix(list, e.Text);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    void SelectByPrefix(ListBox list, string text)
    {
        bool extend = HasPrefix(list) &&
            !(text.Length == 1 && string.Equals(namePrefix, text, StringComparison.OrdinalIgnoreCase));
        namePrefix = extend ? namePrefix + text : text;
        typingList = list;
        typingIdle.Restart();
        int start = Math.Max(0, list.SelectedIndex + (extend ? 0 : 1));
        for (int offset = 0; offset < list.ItemCount; offset++)
        {
            int index = (start + offset) % list.ItemCount;
            if (list.Items[index] is not Entry entry || !entry.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)) continue;
            list.SelectedIndex = index;
            list.ScrollIntoView(index);
            if (list.ContainerFromIndex(index) is not Control) list.UpdateLayout();
            if (list.ContainerFromIndex(index) is Control row) row.Focus();
            break;
        }
    }
}
