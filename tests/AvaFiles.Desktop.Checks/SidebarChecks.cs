using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
                check(Find<TextBlock>("PinLabel").Text == "Unpin this folder" &&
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
                wait(() => File.Exists(saved) && !Names(window).Contains("Pinned project, pinned") && Find<TextBlock>("PinLabel").Text == "Pin this folder",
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
                reopened.FindControl<Button>("PinButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Names(reopened).LastOrDefault() == "Pinned project, pinned", "Pin this folder adds the folder to the end");
            }
            finally { reopened.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
