using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class SidebarChecks
{
    /// <summary>Checks the Explorer-style pin list, the move from pins.json, unpinning, and drive free space.</summary>
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-sidebar-");
        try
        {
            string pinned = fixture.CreateSubdirectory("Pinned project").FullName;
            string settings = fixture.CreateSubdirectory("Settings").FullName;
            File.WriteAllText(Path.Combine(settings, "pins.json"), JsonSerializer.Serialize(new[] { pinned }));
            string[] Names(MainWindow window) => window.FindControl<StackPanel>("Pins")!.Children.OfType<Button>()
                .Select(button => AutomationProperties.GetName(button) ?? "").ToArray();

            var window = new MainWindow(pinned, settings);
            try
            {
                window.Show();
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                wait(() => Find<TextBlock>("Status").Text == "0 items", "pinned folder opened");
                var names = Names(window);
                string[] defaults = [.. new[] { "Desktop", "Documents", "Downloads", "Pictures" }
                    .Where(name => names.Contains(name + ", pinned"))];
                check(names.Length == defaults.Length + 1 && names[^1] == "Pinned project, pinned",
                    $"default folders and pins.json folders share one pin list ({string.Join("; ", names)})");
                check(!Find<Border>("Sidebar").GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is "PINNED" or "PLACES" or "DRIVES"),
                    "the sidebar has no section headings");
                check(Find<StackPanel>("Places").Children.OfType<Button>().Single().Classes.Contains("place") &&
                    AutomationProperties.GetName(Find<StackPanel>("Places").Children[0]) == "Home", "Home leads the sidebar");
                check(Equals(ToolTip.GetTip(Find<Button>("PinButton")), "Unpin this folder") &&
                    AutomationProperties.GetName(Find<Button>("PinButton")) == "Unpin this folder", "the current pinned folder offers Unpin");
                check(Find<StackPanel>("Pins").Children.OfType<Button>().Last().Classes.Contains("active"), "the open pinned folder is highlighted");

                if (OperatingSystem.IsWindows())
                    wait(() => Find<StackPanel>("Drives").Children.OfType<Button>()
                        .Any(button => AutomationProperties.GetName(button)!.EndsWith(" free") &&
                            button.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("space-bar"))),
                        "a ready drive shows its free space and usage bar");
                if (capture != null) ViewChecks.Save(window, capture, "sidebar");

                var pin = Find<StackPanel>("Pins").Children.OfType<Button>().Last();
                var unpin = pin.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Unpin from sidebar"));
                unpin.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                string saved = Path.Combine(settings, "sidebar-pins.json");
                wait(() => File.Exists(saved) && !Names(window).Contains("Pinned project, pinned") && Equals(ToolTip.GetTip(Find<Button>("PinButton")), "Pin this folder"),
                    "the context menu unpins a folder and saves the list");
                check(JsonSerializer.Deserialize<string[]>(File.ReadAllText(saved))!.Length == defaults.Length, "the saved list keeps the default pins");
            }
            finally { window.Close(); }

            var reopened = new MainWindow(pinned, settings);
            try
            {
                reopened.Show();
                wait(() => reopened.FindControl<TextBlock>("Status")!.Text == "0 items", "pinned folder reopened");
                check(!Names(reopened).Contains("Pinned project, pinned"), "an unpinned folder stays unpinned although pins.json still lists it");
                var button = reopened.FindControl<Button>("PinButton")!;
                var point = button.TranslatePoint(new Point(16, 16), reopened)!.Value;
                reopened.MouseDown(point, MouseButton.Left);
                reopened.MouseUp(point, MouseButton.Left);
                wait(() => Names(reopened).LastOrDefault() == "Pinned project, pinned", "Pin this folder adds the folder to the end");
            }
            finally { reopened.Close(); }

            ReorderPins(fixture, wait, check, capture);
        }
        finally { fixture.Delete(true); }
    }

    /// <summary>Checks that a pin's grip replaces its icon under the pointer and that the grip, keyboard, and menu reorder pins.</summary>
    static void ReorderPins(DirectoryInfo fixture, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        string root = fixture.CreateSubdirectory("Reorder").FullName;
        string[] folders = ["Alpha", "Beta", "Gamma"];
        foreach (string name in folders) Directory.CreateDirectory(Path.Combine(root, name));
        string settings = fixture.CreateSubdirectory("Reorder settings").FullName;
        string saved = Path.Combine(settings, "sidebar-pins.json");
        File.WriteAllText(saved, JsonSerializer.Serialize(folders.Select(name => Path.Combine(root, name))));
        var window = new MainWindow(root, settings) { Width = 1280, Height = 720 };
        window.Show();
        try
        {
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var pins = Find<StackPanel>("Pins");
            var address = Find<TextBox>("Address");
            Button Pin(string name) => pins.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == $"{name}, pinned");
            string Order() => string.Join(",", pins.Children.OfType<Button>().Select(button => AutomationProperties.GetName(button)!.Replace(", pinned", "")));
            string Saved() => string.Join(",", JsonSerializer.Deserialize<string[]>(File.ReadAllText(saved))!.Select(Path.GetFileName));
            Point Center(Visual visual)
            {
                Point point = default;
                wait(() =>
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    if (visual.Bounds.Width <= 0 || visual.TranslatePoint(new Point(visual.Bounds.Width / 2, visual.Bounds.Height / 2), window) is not { } center)
                        return false;
                    point = center;
                    var hit = window.InputHitTest(center) as Visual;
                    return hit == visual || hit?.GetVisualAncestors().Contains(visual) == true;
                }, "the pointer can reach the sidebar item");
                return point;
            }
            Border Grip(Button pin) => pin.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("pin-grip"));
            void Settle()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            wait(() => address.Text == root && Order() == "Alpha,Beta,Gamma", "the reorder fixture opens with three pins");
            var alpha = Pin("Alpha");
            var icon = alpha.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().First(path => path.Classes.Contains("sidebar-icon"));
            check(Grip(alpha).Opacity == 0 && icon.Opacity == 1, "a pin shows its folder icon while the pointer is elsewhere");
            check(ToolTip.GetTip(Grip(alpha))?.ToString() == "Drag to reorder · Alt+Up / Alt+Down", "the grip explains how to reorder");
            var grip = Center(Grip(alpha));
            window.MouseMove(grip);
            Settle();
            check(Grip(alpha).Opacity == 1 && icon.Opacity == 0, "the grip takes the icon's place under the pointer");

            var below = Center(Pin("Gamma")) + new Point(0, 8);
            window.MouseDown(grip, MouseButton.Left);
            window.MouseMove(below, RawInputModifiers.LeftMouseButton);
            Settle();
            check(alpha.Classes.Contains("dragging") && Pin("Gamma").Classes.Contains("insert-after"), "a line marks where the dragged pin will go");
            if (capture != null) ViewChecks.Save(window, capture, "sidebar-pin-drag");
            window.MouseUp(below, MouseButton.Left);
            wait(() => Order() == "Beta,Gamma,Alpha" && Saved() == "Beta,Gamma,Alpha", "dropping the grip below the last pin moves it to the end and saves");
            check(address.Text == root, "dragging the grip does not open the folder");

            var beta = Center(Grip(Pin("Beta")));
            window.MouseMove(beta);
            window.MouseDown(beta, MouseButton.Left);
            window.MouseMove(Center(Pin("Alpha")) + new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.MouseUp(Center(Pin("Alpha")) + new Point(0, 8), MouseButton.Left);
            Settle();
            check(Order() == "Beta,Gamma,Alpha" && address.Text == root && !Pin("Beta").Classes.Contains("dragging"), "Escape cancels a pin drag");

            check(Pin("Alpha").Focus(NavigationMethod.Tab), "a pin takes keyboard focus");
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            wait(() => Order() == "Beta,Alpha,Gamma" && Pin("Alpha").IsKeyboardFocusWithin, "Alt+Up moves the focused pin and keeps focus on it");
            check(address.Text == root, "Alt+Up on a pin does not open the parent folder");
            var moveUp = Pin("Alpha").ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Move up   Alt+Up"));
            moveUp.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => Order() == "Alpha,Beta,Gamma" && Saved() == "Alpha,Beta,Gamma", "the pin menu moves a pin up and saves");
            check(!Pin("Alpha").ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Move up   Alt+Up")).IsEnabled,
                "the first pin cannot move up");

            var open = Center(Pin("Gamma"));
            window.MouseMove(open);
            window.MouseDown(open, MouseButton.Left);
            window.MouseUp(open, MouseButton.Left);
            wait(() => address.Text == Path.Combine(root, "Gamma"), "a click on the rest of the pin still opens the folder");
        }
        finally { window.Close(); }
    }
}
