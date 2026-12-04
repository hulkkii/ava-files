using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

/// <summary>"Who is using this?": the real finder against a file this process holds, and the dialog with a fake finder.</summary>
static class FileUsersChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-users-");
        string held = Path.Combine(fixture.FullName, "held.bin");
        string free = Path.Combine(fixture.FullName, "free.txt");
        File.WriteAllText(held, "held");
        File.WriteAllText(free, "free");
        string zip = Path.Combine(fixture.FullName, "locked.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("inside.txt");
        var previous = MainWindow.DefaultFileLockFinder;
        MainWindow? window = null;
        try
        {
            using (var stream = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (FileLocks.Create() is { } real)
                {
                    int self = Environment.ProcessId;
                    check(real.Find([held], default).Any(locker => locker.ProcessId == self), "the finder names the process that holds a file");
                    check(!real.Find([free], default).Any(locker => locker.ProcessId == self), "a file nobody holds names no process");
                    var (inside, truncated) = FileLocks.Expand([fixture.FullName], default);
                    check(!truncated && real.Find(inside, default).Any(locker => locker.ProcessId == self), "a folder is checked through its files");
                }
                if (OperatingSystem.IsWindows())
                {
                    try { File.Move(held, held + ".moved"); throw new Exception("a held file moved"); }
                    catch (IOException ex) { check(FileLocks.IsInUse(ex), "a sharing violation reads as in use"); }
                }
            }
            check(!FileLocks.IsInUse(new IOException("disk full", unchecked((int)0x80070070))) && !FileLocks.IsInUse(new UnauthorizedAccessException()),
                "other failures don't read as in use");

            var fake = new FakeFinder
            {
                Lockers = [new(4242, "Ava Files Setup", "Ava Files Setup 1.4.0", 42), new(77, "Search indexer", null, 0)],
            };
            MainWindow.DefaultFileLockFinder = () => fake;
            window = new MainWindow(fixture.FullName, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var files = Find<ListBox>("Files");
            wait(() => files.ItemCount == 4, "file users fixture loads");
            files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "held.bin");
            files.ContainerFromItem(files.SelectedItem!)!.Focus();

            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Find<TextBox>("PickerQuery").Text = ">who";
            var picker = Find<ListBox>("PickerList");
            wait(() => picker.SelectedItem?.ToString() == "Who is using this?", "Ctrl+P offers Who is using this?");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => window.FileUsersDialog is { IsVisible: true } dialog && Rows(dialog).Length == 2, "the dialog lists the processes");
            var dialogWindow = window.FileUsersDialog!;
            check(dialogWindow.Title == "Who is using held.bin?" && fake.Asked.Single().SequenceEqual([held]), "the dialog checks the selected file");
            check(Text(dialogWindow).Contains("2 programs have it open.") && Text(dialogWindow).Contains("Ava Files Setup   PID 4242") &&
                  Text(dialogWindow).Contains("Ava Files Setup 1.4.0") && Text(dialogWindow).Contains("Search indexer   PID 77"),
                $"each process shows its name, PID and window title ({string.Join(" | ", Text(dialogWindow))})");
            var shows = dialogWindow.GetVisualDescendants().OfType<Button>().Where(button => Equals(button.Content, "Show window")).ToArray();
            check(shows.Length == 2 && shows[0].IsEnabled && !shows[1].IsEnabled &&
                  Avalonia.Automation.AutomationProperties.GetName(shows[0]) == "Show the window of Ava Files Setup",
                "Show window has a name, and is off for a process without a window");
            if (capture != null) ViewChecks.Save(dialogWindow, capture, "file-users");
            shows[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(fake.Shown?.ProcessId == 4242, "Show window brings that process's window forward");
            fake.Lockers = [];
            dialogWindow.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Refresh")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => Text(dialogWindow).Contains("No program has it open right now.") && Rows(dialogWindow).Length == 0, "Refresh checks again");
            dialogWindow.Close();
            wait(() => window.FileUsersDialog == null, "the dialog closes");

            // A failure that says the file is in use names the processes at once.
            fake.Lockers = [new(4242, "Ava Files Setup", null, 42)];
            check(!window.OfferFileUsers(new IOException("disk full", unchecked((int)0x80070070)), [held]), "other failures open nothing");
            check(window.OfferFileUsers(new IOException($"The process cannot access the file '{free}' because it is being used by another process.", unchecked((int)0x80070020)), [held]),
                "an in-use failure opens the dialog");
            wait(() => window.FileUsersDialog is { } shown && Rows(shown).Length == 1 && Text(shown).Any(text => text.Contains("because it is being used by another process")),
                "the dialog repeats the failure and lists the process");
            check(fake.Asked.Last().SequenceEqual([free]), "the file named in the failure is the one checked");
            window.FileUsersDialog!.Close();
            wait(() => window.FileUsersDialog == null, "the failure dialog closes");

            // Opening a ZIP that another program holds offers the list, from either pane.
            if (OperatingSystem.IsWindows())
            {
                using var holder = new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "locked.zip");
                files.ContainerFromItem(files.SelectedItem!)!.Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => window.FileUsersDialog is { } shown && shown.Title == "Who is using locked.zip?", "opening a held ZIP offers who holds it");
                check(fake.Asked.Last().SequenceEqual([zip]), "the held ZIP is the file checked");
                window.FileUsersDialog!.Close();
                wait(() => window.FileUsersDialog == null, "the ZIP dialog closes");

                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var otherFiles = Find<ListBox>("OtherFiles");
                wait(() => otherFiles.IsEnabled && otherFiles.ItemCount == 4, "split pane opens on the fixture");
                otherFiles.SelectedItem = otherFiles.Items.OfType<Entry>().Single(entry => entry.Name == "locked.zip");
                otherFiles.ContainerFromItem(otherFiles.SelectedItem!)!.Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => window.FileUsersDialog is { } shown && shown.Title == "Who is using locked.zip?", "the other pane offers it too");
                window.FileUsersDialog!.Close();
            }
        }
        finally
        {
            window?.Close();
            MainWindow.DefaultFileLockFinder = previous;
            fixture.Delete(true);
        }
    }

    static string[] Text(Window dialog) => dialog.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
    static Control[] Rows(Window dialog) => dialog.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Name == "FileUsersList").Children.ToArray();

    sealed class FakeFinder : IFileLockFinder
    {
        public FileLocker[] Lockers = [];
        public FileLocker? Shown;
        readonly List<string[]> asked = [];
        public string[][] Asked { get { lock (asked) return asked.ToArray(); } }
        public bool CanShowWindows => true;

        public IReadOnlyList<FileLocker> Find(IReadOnlyList<string> files, CancellationToken token)
        {
            lock (asked) asked.Add(files.ToArray());
            return Lockers;
        }

        public bool ShowWindow(FileLocker locker) { Shown = locker; return true; }
    }
}
