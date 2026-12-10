using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

/// <summary>Confirmed permanent deletes from each pane remove only the selected items from disk.</summary>
static class DeleteChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-delete-");
        string folder = fixture.CreateSubdirectory("Folder").FullName;
        string keep = Path.Combine(folder, "keep.txt");
        string file = Path.Combine(folder, "gone.txt");
        string nested = Directory.CreateDirectory(Path.Combine(folder, "Gone")).FullName;
        File.WriteAllText(keep, "keep");
        File.WriteAllText(file, "gone");
        File.WriteAllText(Path.Combine(nested, "inner.txt"), "inner");
        File.SetAttributes(Path.Combine(nested, "inner.txt"), FileAttributes.ReadOnly);
        var window = new MainWindow(folder, fixture.CreateSubdirectory("settings").FullName);
        try
        {
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var files = Find<ListBox>("Files");
            wait(() => files.ItemCount == 3, "the delete fixture lists three items");

            void ConfirmWithEnter(string pane)
            {
                static bool IsDeleteDialog(Window dialog) => dialog.IsVisible && dialog.Title == "Delete permanently";
                wait(() => window.OwnedWindows.Any(IsDeleteDialog), $"Shift+Delete in the {pane} asks before deleting");
                // The confirm button has focus, so Enter deletes.
                window.OwnedWindows.Single(IsDeleteDialog).KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            }

            files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "Gone");
            files.Focus();
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.Shift);
            ConfirmWithEnter("main pane");
            wait(() => !Directory.Exists(nested) && files.ItemCount == 2, "a confirmed delete removes the folder and its read-only file");
            check(File.Exists(file) && File.Exists(keep), "deleting from the main pane leaves unselected items");

            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var other = Find<ListBox>("OtherFiles");
            wait(() => other.ItemCount == 2 && other.IsEnabled, "the split pane shows the same folder");
            other.SelectedItem = other.Items.OfType<Entry>().Single(entry => entry.Name == "gone.txt");
            other.Focus();
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.Shift);
            ConfirmWithEnter("split pane");
            wait(() => !File.Exists(file) && other.ItemCount == 1, "a confirmed delete in the split pane removes its selection");
            check(File.Exists(keep), "deleting from the split pane leaves unselected items");
        }
        finally
        {
            window.Close();
            foreach (var path in Directory.EnumerateFiles(fixture.FullName, "*", SearchOption.AllDirectories))
                File.SetAttributes(path, FileAttributes.Normal);
            fixture.Delete(true);
        }
        Console.WriteLine("Passed permanent delete checks for both panes.");
    }
}
