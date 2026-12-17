using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class TransferChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-transfer-");
        try
        {
            string source = fixture.CreateSubdirectory("Source").FullName;
            string destination = fixture.CreateSubdirectory("Destination").FullName;
            string big = Path.Combine(source, "large.bin");
            File.WriteAllBytes(big, new byte[12 << 20]);
            var written = new DateTime(2024, 3, 5, 10, 30, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(big, written);
            bool NoStage() => !Directory.EnumerateDirectories(destination, ".ava-*").Any();

            // The in-app copy reports every byte and keeps the modification time.
            using (var cancel = new CancellationTokenSource())
            {
                var progress = new TransferProgress(cancel.Token);
                FileActions.Transfer(big, destination, false, progress: progress);
                check(progress.CopiedBytes == 12 << 20 && File.GetLastWriteTimeUtc(Path.Combine(destination, "large.bin")) == written,
                    "copy reports progress and keeps the modification time");
                File.Delete(Path.Combine(destination, "large.bin"));
                cancel.Cancel();
                try { FileActions.Transfer(big, destination, false, progress: progress); throw new Exception("canceled copy finished"); }
                catch (OperationCanceledException) { }
                check(!File.Exists(Path.Combine(destination, "large.bin")) && NoStage(), "canceled copy leaves nothing in the destination");
            }

            // Exercise the cross-volume path even on machines with only one drive.
            string original = Path.Combine(source, "edit.txt");
            string copy = Path.Combine(destination, "edit.txt");
            File.WriteAllText(original, "original");
            File.SetLastWriteTimeUtc(original, written);
            TransferProgress.AfterChunk = () => File.SetLastWriteTimeUtc(original, written.AddMinutes(1));
            try { FileActions.MoveFileByCopy(original, copy, false, new TransferProgress(default)); throw new Exception("move hid an edit"); }
            catch (IOException ex) when (ex.Message.Contains("changed during the move")) { }
            finally { TransferProgress.AfterChunk = null; }
            check(File.Exists(original) && File.ReadAllText(copy) == "original" && NoStage(), "move keeps a changed source");
            File.WriteAllText(original, "updated");
            FileActions.MoveFileByCopy(original, copy, true, null);
            check(!File.Exists(original) && File.ReadAllText(copy) == "updated" && NoStage(), "move replaces the target and removes an unchanged source");
            File.Delete(copy);

            // A file written during a move into an already copied folder stays in the source, and the move reports it.
            string tree = Directory.CreateDirectory(Path.Combine(fixture.FullName, "Tree")).FullName;
            Directory.CreateDirectory(Path.Combine(tree, "a"));
            Directory.CreateDirectory(Path.Combine(tree, "b"));
            File.WriteAllBytes(Path.Combine(tree, "a", "first.bin"), new byte[1 << 20]);
            File.WriteAllBytes(Path.Combine(tree, "b", "second.bin"), new byte[1 << 20]);
            string moved = Path.Combine(fixture.FullName, "Moved");
            using (var cancel = new CancellationTokenSource())
            {
                var progress = new TransferProgress(cancel.Token);
                // Folders are listed in file system order, which isn't alphabetical everywhere. The late file goes into
                // the folder copied first, while the other folder is being copied.
                string? firstFile = null;
                string Folder(string file) => file == "first.bin" ? "a" : "b";
                TransferProgress.AfterChunk = () =>
                {
                    firstFile ??= progress.Current;
                    string late = Path.Combine(tree, Folder(firstFile), "late.txt");
                    if (progress.Current != firstFile && !File.Exists(late)) File.WriteAllText(late, "written during the move");
                };
                try { FileActions.MoveDirectoryByCopy(tree, moved, progress); throw new Exception("move hid a late file"); }
                catch (IOException ex) when (ex.Message.Contains("changed during the move")) { }
                finally { TransferProgress.AfterChunk = null; }
                string early = Folder(firstFile!), later = early == "a" ? "b" : "a";
                check(File.Exists(Path.Combine(moved, later, later == "a" ? "first.bin" : "second.bin")) && File.Exists(Path.Combine(tree, early, "late.txt"))
                    && !File.Exists(Path.Combine(tree, early, firstFile!)) && !Directory.Exists(Path.Combine(tree, later)),
                    "move removes only the copied files and keeps one written during the move");
            }

            // Canceling after a read-only file was staged still removes the stage.
            string locked = Directory.CreateDirectory(Path.Combine(fixture.FullName, "Locked")).FullName;
            File.WriteAllText(Path.Combine(locked, "a.txt"), "read-only");
            File.SetAttributes(Path.Combine(locked, "a.txt"), FileAttributes.ReadOnly);
            File.WriteAllBytes(Path.Combine(locked, "z.bin"), new byte[1 << 20]);
            using (var cancel = new CancellationTokenSource())
            {
                var progress = new TransferProgress(cancel.Token);
                TransferProgress.AfterChunk = () => { if (progress.Current == "z.bin") cancel.Cancel(); };
                try { FileActions.Transfer(locked, destination, false, progress: progress); throw new Exception("canceled folder copy finished"); }
                catch (OperationCanceledException) { }
                finally { TransferProgress.AfterChunk = null; }
                check(!Directory.Exists(Path.Combine(destination, "Locked")) && NoStage(), "canceled copy removes a staged read-only file");
            }
            File.SetAttributes(Path.Combine(locked, "a.txt"), FileAttributes.Normal);

            var window = new MainWindow(source, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
            window.Show();
            TransferProgress.AfterChunk = () => Thread.Sleep(120);
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var list = Find<ListBox>("Files");
                var status = Find<TextBlock>("Status");
                var panel = Find<StackPanel>("TransferPanel");
                wait(() => status.Text == "1 item", "transfer fixture loads");
                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var other = Find<ListBox>("OtherFiles");
                wait(() => other.IsEnabled && other.ItemCount == 1, "split pane opens on the source");
                var otherAddress = Find<TextBox>("OtherAddress");
                otherAddress.Focus();
                otherAddress.Text = destination;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => other.IsEnabled && other.ItemCount == 0, "destination opens in the split pane");

                void StartCopy()
                {
                    list.SelectedItem = list.Items.OfType<Entry>().Single(e => e.Name == "large.bin");
                    list.Focus();
                    window.FindControl<StackPanel>("AcrossButtons")!.Children.OfType<Button>().First(b => Equals(b.Content, "Copy here"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                StartCopy();
                wait(() => panel.IsVisible && status.Text!.StartsWith("Copying") && status.Text.Contains(" of 12 MB"), "long copy shows progress");
                var bar = Find<ProgressBar>("TransferBar");
                wait(() => bar.Value > 0, "progress bar advances");
                check(status.Text!.Contains('%') && status.Text.Contains("/s"), "transfer shows percentage and speed");
                var cancelButton = Find<Button>("CancelTransferButton");
                check(Avalonia.Automation.AutomationProperties.GetName(cancelButton) == "Cancel file transfer", "Cancel has an accessible name");
                if (capture != null) ViewChecks.Save(window, capture, "transfer-progress");
                cancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => status.Text == "Copy canceled.", "Cancel stops the copy");
                check(!panel.IsVisible && !File.Exists(Path.Combine(destination, "large.bin")) && NoStage() && File.Exists(big),
                    "canceled copy removes its partial copy and keeps the source");

                StartCopy();
                wait(() => panel.IsVisible, "second copy shows progress");
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => status.Text == "Copy canceled.", "Esc stops the copy");

                StartCopy();
                wait(() => panel.IsVisible, "third copy shows progress");
                window.Close();
                wait(() => window.OwnedWindows.Count == 1, "closing during a copy asks first");
                var prompt = window.OwnedWindows[0];
                check(window.IsVisible, "the window stays open while the prompt asks");
                prompt.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Stop and close"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => !window.IsVisible, "Stop and close closes the window");
                check(!File.Exists(Path.Combine(destination, "large.bin")) && NoStage(), "closing removes the partial copy");
            }
            finally
            {
                TransferProgress.AfterChunk = null;
                window.Close();
            }

            // Delete asks to recycle; Shift+Delete asks to delete permanently, in both panes.
            string doomed = fixture.CreateSubdirectory("Delete").FullName;
            File.WriteAllText(Path.Combine(doomed, "primary.txt"), "x");
            File.WriteAllText(Path.Combine(doomed, "secondary.txt"), "x");
            var deleting = new MainWindow(doomed, fixture.CreateSubdirectory("delete-settings").FullName) { Width = 1280, Height = 800 };
            deleting.Show();
            try
            {
                var list = deleting.FindControl<ListBox>("Files")!;
                wait(() => list.ItemCount == 2, "delete fixture loads");
                Window Prompt() { wait(() => deleting.OwnedWindows.Count == 1, "delete prompt opens"); return deleting.OwnedWindows[0]; }
                static Button Choice(Window prompt, string label) =>
                    prompt.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
                list.SelectedItem = list.Items.OfType<Entry>().Single(e => e.Name == "primary.txt");
                list.ContainerFromItem(list.SelectedItem!)!.Focus();
                deleting.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                var prompt = Prompt();
                // Other systems have no Recycle Bin, so Delete deletes permanently there.
                var confirm = Choice(prompt, OperatingSystem.IsWindows() ? "Move to Recycle Bin" : "Delete permanently");
                wait(() => confirm.IsFocused, "Delete focuses the confirmation button");
                if (capture != null) ViewChecks.Save(prompt, capture, "delete-confirmation");
                prompt.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => deleting.OwnedWindows.Count == 0, "Escape closes the delete prompt");
                check(File.Exists(Path.Combine(doomed, "primary.txt")), "Escape keeps the selected file");
                list.ContainerFromItem(list.SelectedItem!)!.Focus();
                deleting.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                Prompt().KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => !File.Exists(Path.Combine(doomed, "primary.txt")) && list.ItemCount == 1, "Enter confirms Delete");

                deleting.Width = 920;
                deleting.FindControl<Button>("SplitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var other = deleting.FindControl<ListBox>("OtherFiles")!;
                wait(() => other.IsEnabled && other.ItemCount == 1, "split pane lists the remaining file");
                other.SelectedItem = other.Items.OfType<Entry>().Single();
                other.ContainerFromIndex(0)!.Focus();
                deleting.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.Shift);
                prompt = Prompt();
                check(prompt.Title == "Delete permanently", "Shift+Delete asks to delete permanently");
                confirm = Choice(prompt, "Delete permanently");
                wait(() => confirm.IsFocused, "Shift+Delete focuses the confirmation button");
                if (capture != null) ViewChecks.Save(prompt, capture, "delete-permanently-confirmation");
                prompt.UpdateLayout();
                using var frame = prompt.CaptureRenderedFrame();
                var cancel = Choice(prompt, "Cancel");
                var center = cancel.TranslatePoint(new Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), prompt)!.Value;
                prompt.MouseDown(center, MouseButton.Left);
                prompt.MouseUp(center, MouseButton.Left);
                wait(() => deleting.OwnedWindows.Count == 0, "clicking Cancel closes the delete prompt");
                check(File.Exists(Path.Combine(doomed, "secondary.txt")), "Cancel keeps the selected file in the split pane");
                other.ContainerFromIndex(0)!.Focus();
                deleting.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.Shift);
                Prompt().KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => !File.Exists(Path.Combine(doomed, "secondary.txt")) && other.ItemCount == 0, "Enter confirms Shift+Delete in the split pane");
            }
            finally { deleting.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
