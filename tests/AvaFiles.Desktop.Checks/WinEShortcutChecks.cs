using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using AvaFiles.Desktop;
using Microsoft.Win32;

static class WinEShortcutChecks
{
    internal static void Run(string folder, string settings, Action<Func<bool>, string> wait, Action<bool, string> check, string? capture)
    {
        if (!OperatingSystem.IsWindows()) return;

        string classKey = $@"Software\AvaFiles.WinE.Checks.{Guid.NewGuid():N}";
        string commandKey = classKey + @"\shell\opennewwindow\command";
        string executable = Path.Combine(folder, "Ava Files", "AvaFiles.Desktop.exe");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        var shortcut = new WindowsWinEShortcut(executable, classKey);
        var window = new MainWindow(folder, Path.Combine(settings, "win-e"));
        try
        {
            var view = window.FindControl<Button>("ViewButton")!;
            var option = window.FindControl<MenuItem>("WinEOption")!;
            check(!option.IsVisible, "the shortcut is hidden without Windows integration");
            window.InitializeWinEOption(shortcut);
            window.Show();
            var menu = (MenuFlyout)view.Flyout!;
            OpenMenu();
            check(!option.IsChecked, "Win+E starts unchecked");
            var top = TopLevel.GetTopLevel(option)!;
            var center = option.TranslatePoint(option.Bounds.Center - option.Bounds.Position, top)!.Value;
            top.MouseDown(center, MouseButton.Left);
            top.MouseUp(center, MouseButton.Left);
            wait(() => !menu.IsOpen, "click closes View");
            check(shortcut.IsEnabled(), "click enables Win+E");
            using (var key = root.OpenSubKey(commandKey)!)
                check(Equals(key.GetValue(""), $"\"{executable}\"") && Equals(key.GetValue("DelegateExecute"), ""),
                    "Win+E registers a quoted executable and an empty delegate");

            OpenMenu();
            check(option.IsChecked, "View reflects the registered shortcut");
            if (capture != null) ViewChecks.Save(window, capture, "win-e");
            option.Focus();
            TopLevel.GetTopLevel(option)!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => !menu.IsOpen, "Enter closes View");
            check(!shortcut.IsEnabled(), "Enter disables Win+E");
            using (var key = root.OpenSubKey(classKey))
                check(key == null, "disable removes empty keys so the system CLSID is visible again");

            using (var key = root.CreateSubKey(commandKey))
            {
                key.SetValue("", "another explorer.exe");
                key.SetValue("DelegateExecute", "");
            }
            check(!shortcut.TrySetEnabled(true) && shortcut.TrySetEnabled(false), "other applications retain their Win+E registration");
            using (var key = root.OpenSubKey(commandKey)!)
                check(Equals(key.GetValue(""), "another explorer.exe") && Equals(key.GetValue("DelegateExecute"), ""),
                    "another app's values are preserved");

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.FindControl<MenuItem>("LightTheme")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => window.ActualThemeVariant == ThemeVariant.Light, "View uses the light theme");
            OpenMenu();
            check(!option.IsChecked && option.Bounds.Width > 0, "Win+E fits the compact View menu and reflects external changes");
            if (capture != null) ViewChecks.Save(window, capture, "win-e-compact");
            menu.Hide();

            void OpenMenu()
            {
                view.Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => menu.IsOpen && option.IsEffectivelyVisible && option.Bounds.Height > 0, "Win+E option is arranged in View");
            }
        }
        finally
        {
            window.Close();
            root.DeleteSubKeyTree(classKey, throwOnMissingSubKey: false);
        }
    }
}
