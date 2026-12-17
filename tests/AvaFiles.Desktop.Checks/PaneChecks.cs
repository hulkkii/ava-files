using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

static class PaneChecks
{
    internal static void Run(string root, string settings, Action<Func<bool>, string?> wait,
        Action<bool, string> check, string? capture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "navigation")).FullName;
        string alpine = Directory.CreateDirectory(Path.Combine(folder, "Alpine")).FullName;
        string hidden = Path.Combine(folder, ".hidden");
        File.WriteAllText(hidden, "");
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden);
        foreach (var name in new[] { "apple.cs", "my file.txt", "my notes.txt", "zebra.txt" })
            File.WriteAllText(Path.Combine(folder, name), "preview");
        var window = new MainWindow(folder, settings);
        window.Show();
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Drag(string name, double dx)
        {
            var grip = Find<Border>(name);
            var point = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseMove(point + new Vector(dx, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(point + new Vector(dx, 0), MouseButton.Left);
        }
        double savedPreviewWidth = 0;
        try
        {
            var files = Find<ListBox>("Files");
            var sidebar = Find<Border>("Sidebar");
            var preview = Find<Border>("Inspector");
            wait(() => files.ItemCount == 5 && sidebar.Bounds.Width > 0, "loaded pane fixture");
            ViewChecks.SetPreview(window, true);
            Drag("SidebarGrip", 40);
            wait(() => sidebar.Bounds.Width == 220, "drag sidebar edge");
            files.Focus();
            window.KeyTextInput("A");
            wait(() => files.SelectedItem is Entry { Name: "Alpine" }, "jump to matching folder");
            wait(() => preview.IsVisible && Find<TextBlock>("PreviewName").Text == "Alpine", "folder preview");
            check(window.Title == $"{Path.GetFileName(folder)} - Ava Files" && !Find<TextBlock>("PreviewInfo").Text!.Contains(folder),
                "the window title names the current folder and the browse path belongs in the address field");
            check(Find<StackPanel>("SearchTools").Parent == Find<DockPanel>("CommandBar") &&
                Find<Grid>("PreviewFooter").IsVisible && Equals(Find<Button>("ExternalOpen").Content, "Open folder"),
                "search options are in the command bar and the folder preview footer offers Open folder");
            if (capture != null) ViewChecks.Save(window, capture, "browse-folder");
            window.KeyTextInput("a");
            wait(() => files.SelectedItem is Entry { Name: "apple.cs" }, "repeat to cycle to file");
            window.KeyTextInput("a");
            wait(() => files.SelectedItem is Entry { Name: "Alpine" }, "wrap to first matching name");
            window.KeyTextInput("p");
            wait(() => files.SelectedItem is Entry { Name: "apple.cs" }, "extend prefix");
            wait(() => preview.IsVisible && preview.Bounds.Width > 0, "docked preview arranged");
            var original = preview.Width;
            Drag("PreviewGrip", -55);
            wait(() => Math.Abs(preview.Width - original - 55) < 1, "drag preview edge");
            double resized = preview.Width;
            Find<Border>("PreviewGrip").Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            wait(() => preview.Width == resized - 16, "resize preview using keyboard");
            if (capture != null) ViewChecks.Save(window, capture, "resized");

            files.Focus();
            var sshPath = Sftp.Parse("sftp://dev@server/home/dev/a #1.txt");
            check(sshPath.Name == "a #1.txt" && sshPath.Parent == "sftp://dev@server/home/dev" &&
                Sftp.Parse("sftp://dev@server/").Parent == "", "remote paths preserve literal names and stop at the host root");
            var button = Find<Button>("SftpButton");
            button.BringIntoView();
            window.UpdateLayout();
            var point = button.TranslatePoint(new Point(14, 12), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            wait(() => window.OwnedWindows.OfType<SftpWindow>().Any(), "open SSH from sidebar");
            var remote = window.OwnedWindows.OfType<SftpWindow>().Single();
            check(remote.FindControl<CheckBox>("Right")!.IsChecked == false, "SSH defaults to the current pane");
            remote.Close();
            window.Width = 860;
            wait(() => window.Bounds.Width == 860 && preview.IsVisible && Math.Abs(preview.Bounds.Width - preview.Width) < 1,
                "the open preview becomes a drawer at compact width");
            check(Find<TextBox>("Query").Parent == Find<Grid>("NavigationBar"), "search stays beside the address at compact widths");
            double drawerWidth = preview.Width;
            Drag("PreviewGrip", 30);
            wait(() => Math.Abs(preview.Width - drawerWidth + 30) < 1, "resize drawer");
            savedPreviewWidth = preview.Width;
            if (capture != null) ViewChecks.Save(window, capture, "resized-compact");
            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var other = Find<ListBox>("OtherFiles");
            wait(() => other.ItemCount == 5 && other.IsEnabled && !preview.IsVisible, "split opens without the preview overlay");
            if (capture != null) ViewChecks.Save(window, capture, "split-preview-hidden");
            files.Focus();
            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
            var showHidden = Find<CheckBox>("Hidden");
            check(showHidden.Focus(), "focus Hidden files");
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            wait(() => files.ItemCount == 6 && other.ItemCount == 6 && other.IsEnabled, "Hidden files updates both panes");
            other.Focus();
            window.KeyTextInput("my");
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.KeyTextInput("n");
            wait(() => other.SelectedItem is Entry { Name: "my notes.txt" } && files.SelectedItem is Entry { Name: "apple.cs" },
                "spaced prefix acts on the focused split list");
            var address = Find<TextBox>("OtherAddress");
            address.Focus();
            address.SelectAll();
            window.KeyTextInput("z");
            var otherPin = Find<Button>("OtherPinButton");
            check(!otherPin.IsEnabled, "cannot pin an unfinished split address");
            check(address.Text == "z" && other.SelectedItem is Entry { Name: "my notes.txt" }, "typing in address edits the field");
            address.Text = alpine;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => other.ItemCount == 0 && other.IsEnabled, "split pane navigated to Alpine");
            files.Focus();
            otherPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(Equals(ToolTip.GetTip(otherPin), "Unpin this folder") && Equals(ToolTip.GetTip(Find<Button>("PinButton")), "Pin this folder"),
                "right pin targets Alpine even with the left pane focused");
            otherPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            other.Focus();
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control | RawInputModifiers.Alt);
            wait(() => window.OwnedWindows.OfType<SftpWindow>().Any(), "open SSH from the other pane");
            remote = window.OwnedWindows.OfType<SftpWindow>().Single();
            check(remote.FindControl<CheckBox>("Right")!.IsChecked == true, "SSH targets the active right pane");
            remote.FindControl<TextBox>("Host")!.Text = "ssh -p 22 host";
            remote.FindControl<Button>("Connect")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(remote.FindControl<TextBlock>("Message")!.Text!.Contains("user@host"), "reject SSH command options");
            if (capture != null) ViewChecks.Save(remote, capture, "sftp-connect");
            remote.Close();
            MainWindow? opened = null;
            var showWindow = MainWindow.ShowNewWindow;
            MainWindow.ShowNewWindow = child => { opened = child; child.Show(); };
            try
            {
                other.Focus();
                window.KeyPressQwerty(PhysicalKey.N, RawInputModifiers.Control);
                wait(() => opened?.FindControl<TextBox>("Address")?.Text == alpine, "Ctrl+N opens the split pane folder");
            }
            finally { opened?.Close(); MainWindow.ShowNewWindow = showWindow; }
            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => preview.IsVisible, "closing split restores the remembered preview");
        }
        finally { window.Close(); }
        var reopened = new MainWindow(folder, settings);
        try
        {
            reopened.Show();
            var listing = reopened.FindControl<ListBox>("Files")!;
            wait(() => listing.ItemCount == 5 && reopened.FindControl<Border>("Sidebar")!.Bounds.Width == 220, "sidebar width restored");
            listing.SelectedIndex = 0;
            var inspector = reopened.FindControl<Border>("Inspector")!;
            wait(() => inspector.IsVisible && Math.Abs(inspector.Bounds.Width - savedPreviewWidth) < 1, "preview width restored");
        }
        finally { reopened.Close(); }
    }
}
