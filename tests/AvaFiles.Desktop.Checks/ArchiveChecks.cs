using System.IO.Compression;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;
using AvaFiles.Desktop;

internal static class ArchiveChecks
{
    public delegate void WaitFor(Func<bool> ready, [CallerArgumentExpression(nameof(ready))] string? condition = null);

    public static void Run(string root, string settingsDirectory, WaitFor wait, Action<bool, string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "zip checks")).FullName;
        string zip = Path.Combine(folder, "bundle!.ZIP");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("docs/note.txt").Open()))
            {
                writer.Write("first line\nZIP preview marker\n");
                // The clipped snippet begins with "for", but the original line does not.
                writer.Write(new string('x', 240) + "for" + new string('x', 77) + "Regex" + new string('x', 200));
            }
            using var png = archive.CreateEntry("pixel.png").Open();
            png.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAIAAAASFvFNAAAAEUlEQVR4nGP8f4YBApgYYAAAIYEBz5ZbABEAAAAASUVORK5CYII="));
        }

        var original = File.ReadAllBytes(zip);
        var window = new MainWindow(folder, settingsDirectory) { Width = 1280 };
        window.Show();
        try
        {
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
            var list = Find<ListBox>("Files");
            var address = Find<TextBox>("Address");
            var status = Find<TextBlock>("Status");
            var code = Find<AvaloniaEdit.TextEditor>("CodeView");
            var location = new ArchiveLocation(zip, "");
            void Select(string name) => list.SelectedItem = list.Items.OfType<Entry>().Single(entry => entry.Name == name);

            wait(() => list.ItemCount == 1);
            Select("bundle!.ZIP");
            Key(PhysicalKey.Enter, RawInputModifiers.Control);
            wait(() => address.Text == location.ToString() && list.ItemCount == 2);
            check(list.Items.OfType<Entry>().Select(e => e.FileType).SequenceEqual(["Folder", "PNG image"]), "types for ZIP folders and members");
            check(!Find<StackPanel>("FolderActions").IsVisible && !Find<Button>("PinButton").IsEnabled, "read-only ZIP folder actions");

            Select("pixel.png");
            var inspector = Find<ToggleButton>("InspectorToggle");
            if (inspector.IsChecked != true) Key(PhysicalKey.Enter, RawInputModifiers.Control);
            wait(() => Find<TextBlock>("PreviewStatus").Text!.Contains("3 × 2"));
            check(!Find<Button>("ExternalOpen").IsVisible, "ZIP members have no external open action");
            ViewChecks.SetPreview(window, true);

            Find<TextBox>("Query").Text = "preview marker";
            Click("SearchButton");
            wait(() => status.Text!.StartsWith("1 matching line"));
            check(list.Items.OfType<Entry>().Single().Detail == "docs", "ZIP search result detail");
            Select("note.txt");
            wait(() => code.IsVisible && code.SelectedText == "preview marker");
            Find<CheckBox>("UseRegex").IsChecked = true;
            Find<TextBox>("Query").Text = "^for|Regex";
            Click("SearchButton");
            wait(() => list.Items.OfType<Entry>().Any(e => e.Line == 3) && status.Text!.StartsWith("1 matching line"));
            check(list.Items.OfType<Entry>().Single().Match == "Regex", "regex anchors apply to the original line, not the snippet");
            Select("note.txt");
            wait(() => code.IsVisible && code.SelectedText == "Regex");
            Click("RevealButton");
            wait(() => address.Text == (location with { MemberPath = "docs" }).ToString() &&
                list.SelectedItem is Entry { Name: "note.txt", Line: null });
            check(!Find<StackPanel>("SelectionBar").IsVisible, "ZIP members hide physical selection actions");

            list.Focus();
            Key(PhysicalKey.F2);
            check(status.Text == "ZIP contents are read-only.", "rename shortcut blocks ZIP member");
            Key(PhysicalKey.Delete);
            check(status.Text == "ZIP contents are read-only.", "delete shortcut blocks ZIP member");
            Key(PhysicalKey.V, RawInputModifiers.Control);
            check(status.Text == "ZIP contents are read-only.", "paste shortcut blocks ZIP destination");
            Key(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            wait(() => address.Text == location.ToString() && list.SelectedItem is Entry { Name: "docs" });
            Key(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            wait(() => address.Text == folder && list.SelectedItem is Entry { Name: "bundle!.ZIP", IsArchiveMember: false });
            Click("BackButton");
            wait(() => address.Text == location.ToString() && list.ItemCount == 2);
            Click("ForwardButton");
            wait(() => address.Text == folder && list.ItemCount == 1);

            Click("SplitButton");
            var other = Find<ListBox>("OtherFiles");
            var otherAddress = Find<TextBox>("OtherAddress");
            wait(() => other.ItemCount == 1 && other.IsEnabled);
            other.SelectedIndex = 0;
            other.Focus();
            Key(PhysicalKey.Enter);
            wait(() => otherAddress.Text == location.ToString() && other.ItemCount == 2 && other.IsEnabled);
            check(!Find<StackPanel>("AcrossButtons").IsEnabled, "split transfer blocks ZIP destination");
            other.SelectedItem = other.Items.OfType<Entry>().Single(entry => entry.Name == "pixel.png");
            other.Focus();
            Key(PhysicalKey.Enter);
            wait(() => address.Text == location.ToString() && Find<TextBlock>("PreviewStatus").Text!.Contains("3 × 2"));
            check(File.ReadAllBytes(zip).SequenceEqual(original) && Directory.GetFileSystemEntries(folder).Length == 1,
                "ZIP browsing leaves archive bytes intact and creates no files");
        }
        finally
        {
            window.Close();
            Directory.Delete(folder, recursive: true);
        }
    }
}
