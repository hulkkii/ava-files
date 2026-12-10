using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Text.Json;
using AvaFiles.Desktop;

/// <summary>Two windows that share settings keep each other's pins.</summary>
static class PinMergeChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-pin-merge-");
        string settings = fixture.CreateSubdirectory("settings").FullName;
        string first = fixture.CreateSubdirectory("First").FullName, second = fixture.CreateSubdirectory("Second").FullName;
        string pinsFile = Path.Combine(settings, "sidebar-pins.json");
        // Both windows load the pin list before either one changes it.
        var a = new MainWindow(first, settings);
        var b = new MainWindow(second, settings);
        try
        {
            a.Show();
            b.Show();
            string[] Saved() => File.Exists(pinsFile) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(pinsFile)) ?? [] : [];
            a.FindControl<Button>("PinButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => Saved().Contains(first), "the first window saves its pin");
            b.FindControl<Button>("PinButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => Saved().Contains(second), "the second window saves its pin");
            check(Saved().Contains(first), "a pin saved in another window is kept");
        }
        finally
        {
            a.Close();
            b.Close();
        }
        // A hand-edited view file with an empty entry still opens.
        File.WriteAllText(Path.Combine(settings, "folder-views.json"), $"{{{JsonSerializer.Serialize(first)}:null}}");
        var c = new MainWindow(first, settings);
        try
        {
            c.Show();
            wait(() => c.FindControl<TextBlock>("Status")!.Text == "0 items", "a window opens with an empty saved folder view");
        }
        finally
        {
            c.Close();
            fixture.Delete(true);
        }
    }
}
