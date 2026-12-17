using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class RenameChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-rename-");
        var folder = fixture.CreateSubdirectory("Design").FullName;
        var file = Path.Combine(folder, "Release notes.md");
        File.WriteAllText(file, "draft");
        Directory.CreateDirectory(Path.Combine(folder, "Drafts.v1"));
        var window = new MainWindow(folder, fixture.CreateSubdirectory("Settings").FullName);
        var shellOpen = MainWindow.ShellOpen;
        try
        {
            string? opened = null;
            MainWindow.ShellOpen = path => opened = path;
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var files = Find<ListBox>("Files");
            var other = Find<ListBox>("OtherFiles");
            TextBox? Editor() => window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(t => t.Classes.Contains("rename"));
            void ClickName(ListBox list, string name)
            {
                window.UpdateLayout();
                var label = list.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("file-name") && t.Text == name);
                var point = label.TranslatePoint(new Point(8, label.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            void Key(PhysicalKey key) => window.KeyPressQwerty(key, RawInputModifiers.None);
            void Pause()
            {
                var delay = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
                var timer = System.Diagnostics.Stopwatch.StartNew();
                wait(() => timer.Elapsed > delay + TimeSpan.FromMilliseconds(50), "outside the double-click interval");
            }

            wait(() => files.ItemCount == 2, "rename fixture loaded");
            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => other.ItemCount == 2 && other.IsEnabled, "split ready for rename");
            ClickName(files, "Release notes.md");
            Pause();
            check(Editor() == null, "one click only selects");
            ClickName(files, "Release notes.md");
            wait(() => Editor() is { IsFocused: true }, "slow second click edits the selected name");
            check(Editor()!.SelectedText == "Release notes", "the extension stays outside the selection");
            if (capture != null) ViewChecks.Save(window, capture, "rename");
            window.KeyTextInput("Final");
            Key(PhysicalKey.Enter);
            wait(() => files.SelectedItem is Entry { Name: "Final.md" } && other.IsEnabled &&
                other.Items.OfType<Entry>().Any(e => e.Name == "Final.md"), "both lists show the renamed file");
            check(files.IsKeyboardFocusWithin && !File.Exists(file) && File.ReadAllText(Path.Combine(folder, "Final.md")) == "draft",
                "Enter returns to the renamed file and preserves its contents");

            other.Focus();
            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            wait(() => File.Exists(file) && other.SelectedItem is Entry { Name: "Release notes.md" } && other.IsEnabled,
                "Ctrl+Z from the other pane restores the previous name");
            window.KeyPressQwerty(PhysicalKey.Y, RawInputModifiers.Control);
            wait(() => !File.Exists(file) && other.SelectedItem is Entry { Name: "Final.md" } && other.IsEnabled,
                "Ctrl+Y reapplies the rename");

            window.Width = 860;
            Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Find<MenuItem>("Rows22").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => window.Bounds.Width == 860, "compact rename layout");
            ClickName(other, "Drafts.v1");
            Key(PhysicalKey.F2);
            wait(() => Editor() is { IsFocused: true }, "F2 edits the split pane selection");
            check(Editor()!.SelectedText == "Drafts.v1", "the whole folder name is selected");
            if (capture != null) ViewChecks.Save(window, capture, "rename-compact");
            window.KeyTextInput("Cancel");
            Key(PhysicalKey.Escape);
            check(Editor() == null && other.IsKeyboardFocusWithin && Directory.Exists(Path.Combine(folder, "Drafts.v1")),
                "Esc leaves the folder name and focus in the split pane");
            ClickName(other, "Final.md");
            Pause();
            ClickName(other, "Final.md");
            ClickName(other, "Final.md");
            Pause();
            check(opened == Path.Combine(folder, "Final.md") && Editor() == null, "a fast double-click on a selected file opens it");

            Key(PhysicalKey.F2);
            wait(() => Editor() is { IsFocused: true }, "edit the file from the right pane");
            window.KeyTextInput("Published");
            ClickName(files, "Drafts.v1");
            wait(() => files.SelectedItem is Entry { Name: "Drafts.v1" } && other.IsEnabled &&
                other.Items.OfType<Entry>().Any(e => e.Name == "Published.md"), "clicking elsewhere commits and keeps the new selection");
            check(File.ReadAllText(Path.Combine(folder, "Published.md")) == "draft", "the right pane renamed the file on disk");
            Key(PhysicalKey.F2);
            wait(() => Editor() is { IsFocused: true }, "edit the folder before checking a name collision");
            window.KeyTextInput("Published.md");
            Key(PhysicalKey.Enter);
            wait(() => Find<TextBlock>("Status").Text is { Length: > 0 } message && message is not ("Renaming…" or "2 items") &&
                other.IsEnabled, "a name collision reports an error");
            check(Directory.Exists(Path.Combine(folder, "Drafts.v1")) && File.ReadAllText(Path.Combine(folder, "Published.md")) == "draft",
                "rename never overwrites an existing item");
        }
        finally
        {
            MainWindow.ShellOpen = shellOpen;
            window.Close();
            fixture.Delete(true);
        }
    }
}
