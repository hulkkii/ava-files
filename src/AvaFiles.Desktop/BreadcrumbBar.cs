using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public sealed class BreadcrumbBar : Border
{
    readonly StackPanel trail = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly List<(string Path, string Label)> segments = [];
    static readonly Geometry Chevron = Geometry.Parse("M1,1 L4,4 L1,7");
    string? location;
    TextBox? editor;
    Func<string, Task>? navigate;
    Action<Button, string>? acceptDrop;
    internal Func<string, ContextMenu>? FolderMenu { get; set; }
    internal Func<string, CancellationToken, Task<string[]>>? Subfolders { get; set; }
    IEnumerable<Button> Parts => trail.Children.OfType<Button>().Where(b => b.Classes.Contains("crumb"));

    public BreadcrumbBar()
    {
        Child = trail;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Folder breadcrumbs");
        ToolTip.SetTip(this, "Parent folders (Ctrl+Shift+L)");
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
            var buttons = Parts.ToList();
            int index = buttons.FindIndex(b => b.IsKeyboardFocusWithin);
            if (index >= 0)
            {
                buttons[Math.Clamp(index + (e.Key == Key.Left ? -1 : 1), 0, buttons.Count - 1)].Focus(NavigationMethod.Directional);
                e.Handled = true;
            }
        };
        SizeChanged += (_, e) => { if (e.WidthChanged) RenderTrail(); };
        Tapped += (_, e) => { if (e.Source == this || e.Source == trail) Edit(); };
    }

    /// <param name="drop">Lets each folder segment take dropped files.</param>
    internal void Connect(TextBox address, Func<string, Task> open, Action<Button, string>? drop = null)
    {
        editor = address;
        navigate = open;
        acceptDrop = drop;
        address.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty || e.Property == TextBox.TextProperty)
                UpdateVisibility();
        };
        UpdateVisibility();
    }

    void UpdateVisibility()
    {
        if (editor == null) return;
        IsVisible = location != null && !editor.IsKeyboardFocusWithin && editor.Text == location;
        // Keep the editor measurable and keyboard-focusable without painting its frame behind the trail.
        editor.Opacity = IsVisible ? 0 : 1;
        editor.IsHitTestVisible = !IsVisible;
    }

    internal void FocusParent()
    {
        var buttons = Parts.ToArray();
        if (buttons.Length > 0) buttons[Math.Max(0, buttons.Length - 2)].Focus(NavigationMethod.Directional);
    }

    void Edit()
    {
        editor!.Focus();
        editor.SelectAll();
    }

    internal void SetLocation(string path)
    {
        if (location != path)
        {
            location = path;
            segments.Clear();
            for (string? part = path; !string.IsNullOrEmpty(part);)
            {
                if (Sftp.IsRemote(part))
                {
                    var remote = Sftp.Parse(part);
                    segments.Add((part, remote.Name));
                    part = remote.Parent;
                }
                else if (ArchiveLocation.IsArchiveLocation(part))
                {
                    var member = ArchiveLocation.Parse(part);
                    segments.Add((part, member.Name));
                    part = member.ParentAddress;
                }
                else
                {
                    var dir = new DirectoryInfo(part);
                    segments.Add((part, dir.Parent == null ? dir.FullName : dir.Name));
                    part = dir.Parent?.FullName;
                }
            }
            segments.Reverse();
            RenderTrail();
        }
        UpdateVisibility();
    }

    void RenderTrail()
    {
        if (segments.Count == 0 || Bounds.Width <= 0) return;
        trail.Children.Clear();
        double width = Math.Max(0, Bounds.Width - Padding.Left - Padding.Right - BorderThickness.Left - BorderThickness.Right);
        const int separatorWidth = 16;
        var visible = new Stack<Button>();
        var more = PartButton("…");
        AutomationProperties.SetName(more, "Show parent folders");
        ToolTip.SetTip(more, "Show parent folders");
        double overflowWidth = MeasureButton(more);
        double used = 0;
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            var (path, label) = segments[i];
            var part = PartButton(label);
            bool current = i == segments.Count - 1;
            if (current) part.Classes.Add("current");
            ToolTip.SetTip(part, current ? $"{path} · Edit path (Ctrl+L)" : path);
            AutomationProperties.SetName(part, current ? $"Edit path, {label}" : $"Go to {label}");
            part.Click += async (_, _) => { if (current) Edit(); else await navigate!(path); };
            part.Tag = path;
            part.ContextMenu = FolderMenu?.Invoke(path);
            part.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; ShowChildren(part, path); }
            };
            acceptDrop?.Invoke(part, path);
            double partWidth = MeasureButton(part);
            double reserve = i > 0 ? overflowWidth + separatorWidth : 0;
            double remaining = width - used - reserve;
            double available = remaining - (current ? 0 : separatorWidth);
            if (!current && partWidth > available && available < 72) break;
            part.MaxWidth = Math.Clamp(available, 0, partWidth);
            used += part.MaxWidth + (current ? 0 : separatorWidth);
            visible.Push(part);
        }
        int hidden = segments.Count - visible.Count;
        if (hidden > 0)
        {
            var menu = new MenuFlyout();
            foreach (var (path, label) in segments.Take(hidden).Reverse())
            {
                var item = new MenuItem { Header = label };
                ToolTip.SetTip(item, path);
                item.Click += async (_, _) => await navigate!(path);
                menu.Items.Add(item);
            }
            ToolTip.SetTip(more, $"Show {hidden} more parent folders");
            more.Flyout = menu;
            trail.Children.Add(more);
        }
        foreach (var part in visible)
        {
            if (trail.Children.Count != 0)
            {
                var parent = (Button)trail.Children.Last();
                var arrow = new Button
                {
                    Classes = { "quiet" }, Width = separatorWidth, MinWidth = 0, MinHeight = 26, Padding = default,
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                    IsTabStop = false,
                    Content = new Avalonia.Controls.Shapes.Path { Data = Chevron, Width = 5, Height = 8,
                        StrokeThickness = 1.25, Classes = { "crumb-chevron" } }
                };
                string path = parent.Tag as string ?? segments[hidden - 1].Path;
                string label = $"Subfolders of {path}";
                AutomationProperties.SetName(arrow, label);
                ToolTip.SetTip(arrow, label);
                arrow.Click += (_, _) => ShowChildren(arrow, path);
                trail.Children.Add(arrow);
            }
            trail.Children.Add(part);
        }
    }

    async void ShowChildren(Button anchor, string path)
    {
        if (Subfolders == null) return;
        var menu = new MenuFlyout();
        using var request = new CancellationTokenSource();
        void Closed(object? sender, EventArgs e) => request.Cancel();
        menu.Closed += Closed;
        var loading = new MenuItem { Header = "Loading…", IsEnabled = false };
        menu.Items.Add(loading);
        FlyoutBase.SetAttachedFlyout(anchor, menu);
        FlyoutBase.ShowAttachedFlyout(anchor);
        try
        {
            var folders = await Subfolders(path, request.Token);
            if (!menu.IsOpen) return;
            if (folders.Length == 0) { loading.Header = "No subfolders"; return; }
            int shown = 0;
            void ShowPage()
            {
                menu.Items.Clear();
                int end = Math.Min(shown + 60, folders.Length);
                while (shown < end)
                {
                    string folder = folders[shown++];
                    var item = new MenuItem { Header = Sftp.IsRemote(folder) ? Sftp.Parse(folder).Name :
                        ArchiveLocation.IsArchiveLocation(folder) ? ArchiveLocation.Parse(folder).Name : Path.GetFileName(folder) };
                    item.Click += async (_, _) => await navigate!(folder);
                    menu.Items.Add(item);
                }
                if (shown == folders.Length) return;
                var more = new MenuItem { Header = "Next folders…", StaysOpenOnClick = true };
                more.Click += (_, _) => ShowPage();
                menu.Items.Add(more);
            }
            ShowPage();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { loading.Header = ex.Message; }
        finally { menu.Closed -= Closed; }
    }

    double MeasureButton(Button button)
    {
        // Attach first so measurement includes the window font, theme and button template.
        trail.Children.Add(button);
        button.Measure(Size.Infinity);
        double width = button.DesiredSize.Width;
        trail.Children.Remove(button);
        return width;
    }

    static Button PartButton(string label) => new()
    {
        Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Classes = { "quiet", "crumb" }
    };
}
