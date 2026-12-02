using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

static class GitSearchChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-git-search-");
        try
        {
            string root = fixture.CreateSubdirectory("main repo").FullName;
            string source = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
            string linked = Path.Combine(fixture.FullName, "linked worktree");
            string linkedChange = Path.Combine(linked, "linked-only note.txt");
            string staged = Path.Combine(root, "staged needle.txt");
            string unstaged = Path.Combine(root, "unstaged needle.txt");
            string untracked = Path.Combine(source, "untracked needle.md");
            string removed = Path.Combine(root, "removed needle.txt");
            const string phrase = "unique worktree phrase";
            Git(root, "init", "-q");
            File.WriteAllText(staged, "baseline");
            File.WriteAllText(unstaged, "baseline");
            File.WriteAllText(removed, phrase);
            File.WriteAllText(Path.Combine(root, "clean needle.txt"), phrase);
            File.WriteAllText(Path.Combine(root, ".gitignore"), "*.ignored\n");
            Git(root, "add", ".");
            Git(root, "commit", "-qm", "Initial fixture");
            Git(root, "worktree", "add", "-qb", "linked", linked);
            File.WriteAllText(linkedChange, "A change in the linked worktree.");
            File.WriteAllText(staged, $"first line\n{phrase}");
            Git(root, "add", Path.GetFileName(staged));
            File.WriteAllText(unstaged, phrase);
            File.WriteAllText(untracked, phrase);
            File.WriteAllText(Path.Combine(root, "ignored needle.ignored"), phrase);
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".hidden")).FullName, "hidden needle.txt"), phrase);
            File.Delete(removed);

            var window = new MainWindow(source, Path.Combine(fixture.FullName, "prefs")) { Width = 1200, Height = 680 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
                void ClickAt(Control control)
                {
                    var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
                var files = Find<ListBox>("Files");
                var otherFiles = Find<ListBox>("OtherFiles");
                var address = Find<TextBox>("Address");
                var otherAddress = Find<TextBox>("OtherAddress");
                var status = Find<TextBlock>("Status");
                var query = Find<TextBox>("Query");
                var changed = Find<CheckBox>("ChangedScope");
                var filters = Find<WrapPanel>("ActiveFilters");
                var picker = Find<Border>("Picker");
                var pickerQuery = Find<TextBox>("PickerQuery");
                var pickerList = Find<ListBox>("PickerList");
                var changedPicker = Find<ToggleButton>("ChangedPicker");
                void WaitForFile(ListBox list, string path) =>
                    wait(() => list.Items.OfType<Entry>().Any(entry => entry.FullPath == path), path);
                Button ChangedChip() => filters.Children.OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == "Remove Changed files");
                void SelectWorktreeCommand()
                {
                    pickerQuery.Text = ">worktree";
                    wait(() => pickerList.SelectedItem?.ToString() == "Open worktree in other pane", "worktree command");
                    Key(PhysicalKey.Enter);
                    wait(() => pickerQuery.PlaceholderText == "Find a worktree" && pickerList.ItemCount == 1, "worktree choices");
                }

                WaitForFile(files, untracked);
                GitStatusChecks.Run(window, removed, wait, check, capture);
                Key(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
                wait(() => changed.IsVisible && changed.Bounds.Width > 0, "changed search option arranged");
                ClickAt(changed);
                query.Text = phrase;
                query.Focus();
                Key(PhysicalKey.Enter);
                wait(() => status.Text!.StartsWith("3 matching lines"), "changed content search across the worktree");
                check(files.Items.OfType<Entry>().Select(hit => hit.FullPath).ToHashSet().SetEquals([staged, unstaged, untracked]) &&
                    files.Items.OfType<Entry>().Single(hit => hit.FullPath == staged).Line == 2,
                    "changed content search includes staged, unstaged and untracked files");
                if (capture != null) ViewChecks.Save(window, capture, "git-changed-search");
                Find<ComboBox>("Mode").SelectedIndex = 1;
                Find<TextBox>("Glob").Text = "*.txt";
                query.Text = "needle";
                query.Focus();
                Key(PhysicalKey.Enter);
                wait(() => status.Text!.StartsWith("2 matching items"), "changed name search applies the glob");
                check(files.Items.OfType<Entry>().Select(hit => hit.FullPath).ToHashSet().SetEquals([staged, unstaged]),
                    "changed name search excludes clean, hidden and removed items");
                ChangedChip().Focus();
                Key(PhysicalKey.Delete);
                wait(() => status.Text == "0 matching items" && query.IsKeyboardFocusWithin, "remove changed scope with Delete");
                check(changed.IsChecked == false && File.Exists(unstaged), "chip removal leaves files intact");
                ClickAt(changed);
                wait(() => changed.IsChecked == true && ChangedChip().Bounds.Width > 0, "changed chip arranged");
                ClickAt(ChangedChip());
                wait(() => changed.IsChecked == false && status.Text == "0 matching items", "remove changed scope with a pointer");

                files.Focus();
                Key(PhysicalKey.P, RawInputModifiers.Control);
                Key(PhysicalKey.Tab);
                Key(PhysicalKey.Enter);
                check(changedPicker.IsChecked == true, "picker changed scope is keyboard accessible");
                pickerQuery.Focus();
                pickerQuery.Text = "stage needle";
                wait(() => pickerList.SelectedItem?.ToString() == Path.GetFileName(staged), "changed picker prioritizes the staged file");
                Key(PhysicalKey.Enter);
                wait(() => files.SelectedItem is Entry entry && entry.FullPath == staged, "picker reveals the chosen changed file");
                check(files.IsKeyboardFocusWithin && address.Text == root, "changed picker returns focus to the source pane");

                Key(PhysicalKey.P, RawInputModifiers.Control);
                SelectWorktreeCommand();
                check(pickerList.SelectedItem?.ToString() == linked, "primary pane offers the linked worktree");
                if (capture != null) ViewChecks.Save(window, capture, "git-worktree-picker");
                Key(PhysicalKey.Enter);
                wait(() => otherAddress.Text == linked && otherFiles.IsEnabled, "worktree command opens the split directly at its destination");
                check(files.SelectedItem is Entry original && original.FullPath == staged && files.IsKeyboardFocusWithin,
                    "opening the linked worktree preserves the primary selection and focus");

                Key(PhysicalKey.T, RawInputModifiers.Control);
                wait(() => Find<StackPanel>("Tabs").Children.Count == 2 && files.ItemCount > 0, "second primary tab");
                address.Focus();
                address.Text = fixture.FullName;
                Key(PhysicalKey.Enter);
                wait(() => files.Items.OfType<Entry>().Any(entry => entry.FullPath == linked), "second primary tab moved outside the worktree");
                otherFiles.Focus();
                window.Width = 860;
                wait(() => window.Bounds.Width == 860, "compact picker layout");
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                ClickAt(Find<Button>("GoToButton"));
                wait(() => picker.IsVisible && changedPicker.IsVisible && changedPicker.Bounds.Width > 0,
                    "toolbar picker uses the active secondary pane");
                ClickAt(changedPicker);
                wait(() => Find<TextBlock>("PickerStatus").Text!.StartsWith("1 shown · Changed files") &&
                    pickerList.SelectedItem?.ToString() == Path.GetFileName(linkedChange), "linked worktree has independent status");
                if (capture != null) ViewChecks.Save(window, capture, "git-changed-picker-compact");
                pickerQuery.Focus();
                Key(PhysicalKey.Enter);
                wait(() => otherFiles.SelectedItem is Entry entry && entry.FullPath == linkedChange, "secondary picker selects the changed file");
                check(otherFiles.IsKeyboardFocusWithin && address.Text == fixture.FullName,
                    "the changed picker leaves the primary tab in place");
                var sourceEntry = (Entry)otherFiles.SelectedItem!;
                Key(PhysicalKey.P, RawInputModifiers.Control);
                pickerQuery.Focus();
                SelectWorktreeCommand();
                check(pickerList.SelectedItem?.ToString() == root, "secondary pane offers the main worktree");
                Key(PhysicalKey.Enter);
                WaitForFile(files, staged);
                check(address.Text == root && otherAddress.Text == linked && ReferenceEquals(otherFiles.SelectedItem, sourceEntry) &&
                    otherFiles.IsKeyboardFocusWithin && Find<StackPanel>("Tabs").Children.Count == 2,
                    "secondary command opens the worktree in the active primary tab and preserves its source");

                files.Focus();
                Key(PhysicalKey.W, RawInputModifiers.Control);
                wait(() => Find<StackPanel>("Tabs").Children.Count == 1 && address.Text == root && files.ItemCount > 0,
                    "closing the destination tab returns to the original primary tab");
            }
            finally { window.Close(); }
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (var file in fixture.EnumerateFiles("*", SearchOption.AllDirectories))
                    if (file.IsReadOnly) file.IsReadOnly = false;
            // A canceled Git process can briefly hold .git/config open on Windows.
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                try { fixture.Delete(true); break; }
                catch (IOException) when (OperatingSystem.IsWindows() && elapsed.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(50);
                }
            }
        }
    }

    internal static void Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-c", "user.name=Ava Files", "-c", "user.email=ava@example.invalid",
            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=.git/disabled-hooks" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        var error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        if (git.ExitCode != 0) throw new Exception(error);
    }
}
