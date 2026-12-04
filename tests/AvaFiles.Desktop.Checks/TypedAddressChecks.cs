using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

/// <summary>Both address fields expand an Explorer-style address such as %LOCALAPPDATA%\Programs.</summary>
static class TypedAddressChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-typed-");
        string target = fixture.CreateSubdirectory("Target folder").FullName;
        string nested = Directory.CreateDirectory(Path.Combine(target, "sub")).FullName;
        Environment.SetEnvironmentVariable("AVA_TYPED_FOLDER", target);
        var window = new MainWindow(fixture.FullName, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var address = Find<TextBox>("Address");
            wait(() => address.Text == fixture.FullName, "typed address fixture loads");
            // Windows variable names ignore case, as in File Explorer.
            address.Text = OperatingSystem.IsWindows() ? "%ava_typed_folder%" : "%AVA_TYPED_FOLDER%";
            address.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => address.Text == target && Find<ListBox>("Files").ItemCount == 1, "the address field expands an environment variable");

            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var otherAddress = Find<TextBox>("OtherAddress");
            wait(() => Find<ListBox>("OtherFiles").IsEnabled && otherAddress.Text?.Length > 0, "split pane opens");
            otherAddress.Text = "\"" + Path.Combine("%AVA_TYPED_FOLDER%", "sub") + "\"";
            otherAddress.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => otherAddress.Text == nested, "the other pane expands a quoted address with a variable");
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable("AVA_TYPED_FOLDER", null);
            fixture.Delete(true);
        }
    }
}
