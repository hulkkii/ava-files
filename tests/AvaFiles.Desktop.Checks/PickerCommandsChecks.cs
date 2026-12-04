using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using AvaFiles.Desktop;

/// <summary>Ctrl+Shift+P opens the picker with commands listed, from either pane and from an open file picker.</summary>
static class PickerCommandsChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-commands-");
        File.WriteAllText(Path.Combine(fixture.FullName, "notes.txt"), "notes");
        var window = new MainWindow(fixture.FullName, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var files = Find<ListBox>("Files");
            var query = Find<TextBox>("PickerQuery");
            var picker = Find<ListBox>("PickerList");
            var panel = Find<Control>("Picker");
            string[] Choices() => picker.Items.Select(item => item?.ToString() ?? "").ToArray();
            wait(() => files.ItemCount == 2, "commands fixture loads");
            files.Focus();

            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
            wait(() => panel.IsVisible && query.Text == ">" && Choices().Contains("Open terminal here"), "Ctrl+Shift+P opens the picker with commands listed");
            check(query.CaretIndex == 1 && query.IsKeyboardFocusWithin, "the caret waits after > for a command name");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            wait(() => !panel.IsVisible, "Escape closes the commands");

            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            wait(() => panel.IsVisible && query.Text == "", "Ctrl+P still opens the file picker");
            query.Text = "split";
            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
            wait(() => query.Text == ">split" && picker.SelectedItem?.ToString() == "Split pane", "Ctrl+Shift+P in the picker switches to commands and keeps the text");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            var otherFiles = Find<ListBox>("OtherFiles");
            wait(() => !panel.IsVisible && otherFiles.IsEnabled && otherFiles.ItemCount == 2, "the command runs from the switched picker");

            otherFiles.SelectedIndex = 0;
            otherFiles.ContainerFromIndex(0)!.Focus();
            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
            wait(() => panel.IsVisible && query.Text == ">" && Choices().Contains("Close split pane"), "Ctrl+Shift+P works from the other pane");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            wait(() => !panel.IsVisible && otherFiles.IsKeyboardFocusWithin, "closing the commands returns to the other pane");
        }
        finally
        {
            window.Close();
            fixture.Delete(true);
        }
    }
}
