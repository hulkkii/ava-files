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
                string child = Directory.CreateDirectory(Path.Combine(pinned, "Source")).FullName;
                var arrow = pin.GetVisualDescendants().OfType<Button>().Single();
                var center = arrow.TranslatePoint(new Point(9, 10), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                Button? ChildRow() => Find<StackPanel>("Pins").GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => AutomationProperties.GetName(b) == "Source");
                wait(() => ChildRow() is { Bounds.Width: > 0 }, "pin expands on arrow click");
                check(Find<TextBox>("Address").Text == pinned, "expansion preserves the current folder");
                if (capture != null) ViewChecks.Save(window, capture, "sidebar-tree");
                pin.Focus();
                window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
                wait(() => ChildRow()?.IsFocused == true, "right focuses the child folder");
                window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
                wait(() => pin.IsFocused, "left returns to the parent");
                window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
                wait(() => ChildRow() == null, "left collapses the pin");
                Directory.Delete(child);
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

            var followed = new MainWindow(Directory.CreateDirectory(Path.Combine(pinned, "Nested")).FullName, settings);
            try
            {
                followed.Show();
                var follow = followed.FindControl<MenuItem>("FollowFolder")!;
                wait(() => followed.FindControl<TextBlock>("Status")!.Text == "0 items", "nested folder opened");
                check(!follow.IsChecked, "following the active pane is opt-in");
                follow.IsChecked = true;
                follow.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => followed.FindControl<StackPanel>("Pins")!.GetVisualDescendants().OfType<Button>()
                    .Any(b => AutomationProperties.GetName(b) == "Nested" && b.Classes.Contains("active")), "tree follows current folder");
            }
            finally { followed.Close(); }

            ReorderPins(fixture, wait, check, capture);
            OfflineHost(fixture, wait, check, capture);
        }
        finally { fixture.Delete(true); }
    }

    static void OfflineHost(DirectoryInfo fixture, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        string root = fixture.CreateSubdirectory("Offline").FullName;
        File.WriteAllText(Path.Combine(root, "Keep.txt"), "keep");
        string settings = fixture.CreateSubdirectory("OfflineSettings").FullName;
        File.WriteAllText(Path.Combine(settings, "sidebar-pins.json"), """["sftp://dev@127.0.0.1/work"]""");
        // Accept TCP but never send an SSH banner. No external host or credentials are needed.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var window = new MainWindow(root, settings);
        window.SshConfig.Options[Tmds.Ssh.SshConfigOption.Port] = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port.ToString();
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        try
        {
            window.Show();
            var files = Find<ListBox>("Files");
            wait(() => files.ItemCount == 1, "local folder before SSH");
            files.SelectedIndex = 0;
            var selected = files.SelectedItem;
            var pin = Find<StackPanel>("Pins").Children.OfType<Button>().Single();
            var expand = pin.GetVisualDescendants().OfType<Button>().Single();
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(!listener.Pending() && Find<TextBlock>("Status").Text!.Contains("Open the SSH host"),
                "expanding a disconnected pin does not connect");
            var error = Find<Border>("SftpError");
            var point = pin.TranslatePoint(new Point(42, 16), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            wait(listener.Pending, "SSH connection started on click");
            check(files.SelectedItem == selected && !error.IsVisible, "keep selection while connecting");
            wait(() => error.IsVisible, "SSH connection timed out");
            check(files.SelectedItem == selected && Find<TextBox>("Address").Text == root &&
                AutomationProperties.GetHelpText(pin) == "SSH connection failed", "failed SSH preserves folder and marks pin");
            if (capture != null) ViewChecks.Save(window, capture, "ssh-offline");
            listener.Stop();
            Find<Button>("SftpRetry").Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => error.IsVisible && Find<TextBlock>("SftpMessage").Text!.Contains("127.0.0.1"), "retry the failed host");
            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var other = Find<ListBox>("OtherFiles");
            wait(() => other.ItemCount == 1 && other.IsEnabled, "right folder before SSH");
            other.SelectedIndex = 0;
            var address = Find<TextBox>("OtherAddress");
            address.Focus();
            address.Text = "ssh other@127.0.0.1";
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => error.IsVisible && Find<TextBlock>("SftpMessage").Text!.Contains("other@") && other.IsEnabled, "right SSH failure");
            check(other.SelectedIndex == 0 && address.Text == root && files.SelectedItem == selected, "both panes kept their selections");
            window.Width = 860;
            window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            wait(() => window.Bounds.Width == 860, "compact SSH error");
            if (capture != null) ViewChecks.Save(window, capture, "ssh-offline-compact");
        }
        finally { window.Close(); }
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
