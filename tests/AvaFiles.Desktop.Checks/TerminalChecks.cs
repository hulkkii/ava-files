using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;
using RoyalTerminal.Terminal;

static class TerminalChecks
{
    /// <summary>Runs a real shell in a temporary folder: Ctrl+J, keys going to the shell, cd to the pane's folder, hide and exit.</summary>
    internal static void Run(Action<Func<bool>, string?> settle, Action<bool, string> check, string? capture)
    {
        // The terminal parses shell output on render ticks, and the shell waits for replies to its startup queries.
        void wait(Func<bool> ready, string label) => settle(() => { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); return ready(); }, label);
        check(MainWindow.ChangeDirectoryCommand(new TerminalCommandSpec("pwsh.exe", []), @"C:\it's") == @"Set-Location -LiteralPath 'C:\it''s'" &&
              MainWindow.ChangeDirectoryCommand(new TerminalCommandSpec(@"C:\Windows\system32\cmd.exe", []), @"C:\a b") == "cd /d \"C:\\a b\"" &&
              MainWindow.ClearLineKeys(new TerminalCommandSpec(@"C:\Windows\system32\cmd.exe", [])) == "\u001b" &&
              MainWindow.ClearLineKeys(new TerminalCommandSpec("/bin/bash", [])) == "\u0005\u0015" &&
              MainWindow.ChangeDirectoryCommand(new TerminalCommandSpec("/bin/bash", []), "/tmp/it's") == "cd '/tmp/it'\\''s'",
            "cd commands quote folders for each shell");
        check(MainWindow.ChangeDirectoryCommand(new TerminalCommandSpec("pwsh.exe", []), "C:\\a\u2019;b\u2018c") == "Set-Location -LiteralPath 'C:\\a\u2019\u2019;b\u2018\u2018c'" &&
              MainWindow.ChangeDirectoryCommand(new TerminalCommandSpec("/bin/bash", []), "/tmp/a\rb") == null,
            "cd commands double typographic quotes for PowerShell and refuse control characters");

        var ssh = MainWindow.SshShell(Sftp.Parse("sftp://dev@work/home/dev/it's a folder"));
        check(ssh.Arguments[^2] == "dev@work" && ssh.Arguments[^3] == "--" &&
            ssh.Arguments[^1] == "cd '/home/dev/it'\\''s a folder' && exec \"$SHELL\" -l" &&
            ssh.Arguments.Contains("StrictHostKeyChecking=yes"), "SSH keeps the host separate and quotes the remote directory");

        check(MainWindow.SshShell(Sftp.Parse("sftp://dev@work/C:/docs & notes")).Arguments[^1] == "dev@work",
            "use a plain SSH shell for Windows paths");
        var fixture = Directory.CreateTempSubdirectory("ava-terminal-");
        var shell = MainWindow.TerminalShell;
        MainWindow.TerminalShell = () => OperatingSystem.IsWindows()
            ? new TerminalCommandSpec(Path.Combine(Environment.SystemDirectory, "cmd.exe"), [])
            : new TerminalCommandSpec("/bin/sh", []);
        string here = OperatingSystem.IsWindows() ? "cd" : "pwd";
        string enter = OperatingSystem.IsWindows() ? "\r" : "\n";
        try
        {
            string root = fixture.CreateSubdirectory("Work").FullName;
            string child = Directory.CreateDirectory(Path.Combine(root, "Child folder")).FullName;
            string settingsFolder = fixture.CreateSubdirectory("Settings").FullName;
            var window = new MainWindow(root, settingsFolder);
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var drawer = Find<Border>("TerminalDrawer");
                var toggle = Find<ToggleButton>("TerminalToggle");
                var tabs = Find<StackPanel>("Tabs");
                wait(() => files.ItemCount == 1, "terminal fixture listed");
                files.Focus();

                window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
                wait(() => drawer.IsVisible && toggle.IsChecked == true && window.Terminal is { HasActiveSession: true } &&
                    window.Terminal.IsKeyboardFocusWithin, "Ctrl+J opens a focused shell in the drawer");
                var terminal = window.Terminal!;
                var row = Find<Grid>("WorkArea").RowDefinitions[2];
                check(row.ActualHeight >= 90, "the drawer has room below the panes");
                var splitter = Find<GridSplitter>("TerminalSplitter");
                double before = row.ActualHeight;
                var grip = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
                window.MouseMove(grip, RawInputModifiers.None);
                window.MouseDown(grip, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(grip + new Vector(0, -40), RawInputModifiers.LeftMouseButton);
                window.MouseMove(grip + new Vector(0, -80), RawInputModifiers.LeftMouseButton);
                window.MouseUp(grip + new Vector(0, -80), MouseButton.Left, RawInputModifiers.None);
                wait(() => row.ActualHeight >= before + 60, "dragging the splitter up makes the terminal taller");
                double dragged = row.ActualHeight;
                terminal.Focus();

                window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.T, RawInputModifiers.Control);
                check(tabs.Children.Count == 1, "app shortcuts leave the shell's keys alone");
                // cmd received ^T. Escape clears its input line, and must reach the shell instead of the app.
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                check(drawer.IsVisible && terminal.IsKeyboardFocusWithin, "Escape stays in the terminal");

                check(terminal.TerminalFontSize == 12, "the terminal starts at 12 points");
                window.KeyPressQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
                window.KeyPressQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
                check(terminal.TerminalFontSize == 10 && File.ReadAllText(Path.Combine(settingsFolder, "terminal-font-size.txt")) == "10",
                    "Ctrl+Minus shrinks the terminal font and remembers it");
                window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
                check(terminal.TerminalFontSize == 12, "Ctrl+0 resets the terminal font");
                window.KeyPressQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
                window.KeyReleaseQwerty(PhysicalKey.Minus, RawInputModifiers.Control);

                string startFile = Path.Combine(root, "start.txt");
                // Escape cleared cmd's line. /bin/sh has no line editor, so ^T and Escape are still there: Ctrl+U drops them.
                if (!OperatingSystem.IsWindows()) terminal.SendInput("\u0015");
                terminal.SendInput($"{here} > start.txt{enter}");
                wait(() => SameFolder(ReadTrimmed(startFile), root), "the shell starts in the pane's folder");

                window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
                wait(() => !drawer.IsVisible && toggle.IsChecked == false && files.IsKeyboardFocusWithin,
                    "Ctrl+J in the terminal hides it and returns focus to the files");
                check(window.Terminal == terminal && terminal.HasActiveSession, "a hidden terminal keeps its shell");

                files.SelectedItem = files.Items.OfType<Entry>().Single();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => window.FindControl<TextBox>("Address")!.Text == child, "the pane opens the child folder");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => drawer.IsVisible && window.Terminal == terminal && terminal.IsKeyboardFocusWithin, "the toolbar button shows the same shell");
                wait(() => Math.Abs(row.ActualHeight - dragged) < 1, "the drawer reopens at the dragged height");
                Find<Button>("TerminalCdButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string childFile = Path.Combine(child, "child.txt");
                terminal.SendInput($"{here} > child.txt{enter}");
                wait(() => SameFolder(ReadTrimmed(childFile), child), "cd changes the shell to the pane's folder");
                if (capture != null) ViewChecks.Save(window, capture, "terminal");

                terminal.SendInput($"exit{enter}");
                wait(() => !drawer.IsVisible && window.Terminal == null, "exiting the shell closes the drawer");
                window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control);
                wait(() => drawer.IsVisible && window.Terminal is { HasActiveSession: true, Pty.ChildPid: > 0 } next && next != terminal, "Ctrl+J then starts a new shell");
                check(!terminal.HasActiveSession,"an exited shell's pseudoconsole is stopped");
            }
            finally
            {
                using var last = window.Terminal?.Pty is { ChildPid: > 0 } pty ? System.Diagnostics.Process.GetProcessById(pty.ChildPid) : null;
                window.Close();
                if (last != null) wait(() => last.HasExited, "closing the window stops the shell");
            }
        }
        finally
        {
            MainWindow.TerminalShell = shell;
            try { fixture.Delete(true); } catch (IOException) { } // A shell can hold the folder briefly after it exits.
        }
    }

    // The shell may print a temp folder in long form where .NET gave its 8.3 short form. The file landing in the
    // folder already shows the shell's working folder, so compare the trailing names.
    static bool SameFolder(string? printed, string folder) => printed != null &&
        printed.EndsWith(Path.DirectorySeparatorChar + Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(Path.GetDirectoryName(printed)), Path.GetFileName(Path.GetDirectoryName(folder)), StringComparison.OrdinalIgnoreCase);

    static string? ReadTrimmed(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (IOException) { return null; }
    }
}
