using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class KeyboardNavigationChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-keyboard-");
        try
        {
            string root = fixture.CreateSubdirectory("Folders").FullName;
            string alpha = Directory.CreateDirectory(Path.Combine(root, "Alpha")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(alpha, "Child")).FullName;
            Directory.CreateDirectory(Path.Combine(root, "Beta"));
            File.WriteAllText(Path.Combine(child, "Read me.txt"), "Keyboard navigation fixture.");
            var window = new MainWindow(root, fixture.CreateSubdirectory("Settings").FullName);
            try
            {
                window.Show();
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var other = Find<ListBox>("OtherFiles");
                var address = Find<TextBox>("Address");
                var otherAddress = Find<TextBox>("OtherAddress");
                void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
                {
                    window.KeyPressQwerty(key, mods);
                    window.KeyReleaseQwerty(key, mods);
                }
                void Selected(ListBox list, string name) =>
                    wait(() => list.IsKeyboardFocusWithin && list.SelectedItem is Entry entry && entry.Name == name,
                        $"{list.Name} selects {name} with keyboard focus");
                void Loaded(ListBox list, TextBox location, string path, int count) =>
                    wait(() => location.Text == path && list.IsEnabled && list.ItemCount == count && list.IsKeyboardFocusWithin,
                        $"{list.Name} keeps focus in {path} after navigation");

                wait(() => address.Text == root && files.ItemCount == 2, "starting folder loaded");
                files.Focus();
                Key(PhysicalKey.ArrowDown);
                Selected(files, "Alpha");
                Key(PhysicalKey.Enter);
                Loaded(files, address, alpha, 1);
                Key(PhysicalKey.ArrowDown);
                Selected(files, "Child");
                Key(PhysicalKey.Enter);
                Loaded(files, address, child, 1);
                Key(PhysicalKey.ArrowDown);
                Selected(files, "Read me.txt");
                if (capture != null) ViewChecks.Save(window, capture, "keyboard-folder-navigation");
                Key(PhysicalKey.Backspace);
                Loaded(files, address, alpha, 1);
                Selected(files, "Child");
                Key(PhysicalKey.Backspace);
                Loaded(files, address, root, 2);
                Selected(files, "Alpha");
                Key(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
                Loaded(files, address, alpha, 1);

                address.Focus();
                address.Text = alpha + "x";
                address.CaretIndex = address.Text.Length;
                Key(PhysicalKey.Backspace);
                check(address.IsKeyboardFocusWithin && address.Text == alpha &&
                    files.Items.OfType<Entry>().Any(entry => entry.FullPath == child), "Backspace edits the address when it has focus");
                files.Focus();
                Key(PhysicalKey.Backspace);
                Loaded(files, address, root, 2);
                Selected(files, "Alpha");

                window.Width = 860;
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => otherAddress.Text == root && other.ItemCount == 2 && other.IsEnabled, "secondary folder loaded");
                other.Focus();
                Key(PhysicalKey.ArrowDown);
                Selected(other, "Alpha");
                Key(PhysicalKey.Enter);
                Loaded(other, otherAddress, alpha, 1);
                Key(PhysicalKey.ArrowDown);
                Selected(other, "Child");
                Key(PhysicalKey.Enter);
                Loaded(other, otherAddress, child, 1);
                Key(PhysicalKey.ArrowDown);
                Selected(other, "Read me.txt");
                if (capture != null) ViewChecks.Save(window, capture, "keyboard-folder-navigation-compact");
                Key(PhysicalKey.Backspace);
                Loaded(other, otherAddress, alpha, 1);
                Selected(other, "Child");
                Key(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                Loaded(other, otherAddress, root, 2);
                Selected(other, "Alpha");
                Key(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
                Loaded(other, otherAddress, alpha, 1);
                check(address.Text == root && files.SelectedItem is Entry { Name: "Alpha" },
                    "secondary navigation leaves the primary path and selection in place");

                var childName = other.ContainerFromIndex(0)!.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.IsEffectivelyVisible && text.Text == "Child");
                using (window.CaptureRenderedFrame()) { }
                var point = childName.TranslatePoint(new Point(childName.Bounds.Width / 2, childName.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Loaded(other, otherAddress, child, 1);
                Key(PhysicalKey.ArrowDown);
                Selected(other, "Read me.txt");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
