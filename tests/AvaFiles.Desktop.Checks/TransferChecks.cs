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
                TransferProgress.AfterChunk = () =>
                {
                    if (progress.Current == "second.bin" && !File.Exists(Path.Combine(tree, "a", "late.txt")))
                        File.WriteAllText(Path.Combine(tree, "a", "late.txt"), "written during the move");
                };
                try { FileActions.MoveDirectoryByCopy(tree, moved, progress); throw new Exception("move hid a late file"); }
                catch (IOException ex) when (ex.Message.Contains("changed during the move")) { }
                finally { TransferProgress.AfterChunk = null; }
                check(File.Exists(Path.Combine(moved, "b", "second.bin")) && File.Exists(Path.Combine(tree, "a", "late.txt"))
                    && !File.Exists(Path.Combine(tree, "a", "first.bin")) && !Directory.Exists(Path.Combine(tree, "b")),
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
        }
        finally { fixture.Delete(true); }
    }
}
