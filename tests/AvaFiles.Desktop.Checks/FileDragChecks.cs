using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class FileDragChecks
{
    /// <summary>Checks that a row's name or icon starts a file drag and that rows, panes, and pins accept dropped files.</summary>
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-file-drag-");
        try
        {
            string root = fixture.CreateSubdirectory("Root").FullName;
            string inbox = Directory.CreateDirectory(Path.Combine(root, "Inbox")).FullName;
            string archive = Directory.CreateDirectory(Path.Combine(root, "Archive")).FullName;
            foreach (string name in new[] { "a.txt", "bravo", "c.txt", "d.txt" })
                File.WriteAllText(Path.Combine(root, name), name);
            string many = fixture.CreateSubdirectory("Many").FullName;
            for (int i = 0; i < 80; i++) File.WriteAllText(Path.Combine(many, $"File {i:00}.txt"), "");

            var window = new MainWindow(root, fixture.CreateSubdirectory("Settings").FullName) { Width = 1280, Height = 720 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var status = Find<TextBlock>("Status");
                var outline = Find<Canvas>("FilesSelectionOverlay").Children.OfType<Border>().Single();
                Find<ToggleButton>("InspectorToggle").IsChecked = false;
                Point At(Visual visual, double x, double y) => visual.TranslatePoint(new Point(x, y), window)!.Value;
                ListBoxItem Row(string name) => files.GetRealizedContainers().OfType<ListBoxItem>()
                    .Single(row => (row.DataContext as Entry)?.Name == name);
                Point Name(string name)
                {
                    var text = Row(name).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == name);
                    return At(text, 6, text.Bounds.Height / 2);
                }
                void Arranged(int count) => wait(() =>
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    return files.ItemCount == count && files.GetRealizedContainers().Count() == count &&
                        files.GetRealizedContainers().All(row => row.Bounds.Height > 0);
                }, $"{count} rows arranged");
                Arranged(6);

                List<string[]> started = [];
                window.PrimaryDrag.Run = (_, data, effects) =>
                {
                    started.Add(data.TryGetValues(FileDrag.PathFormat) ?? []);
                    check(effects == (DragDropEffects.Copy | DragDropEffects.Move), "a file drag offers Copy and Move");
                    return Task.FromResult(DragDropEffects.None);
                };
                void DragFrom(Point from, RawInputModifiers mods = RawInputModifiers.None)
                {
                    window.MouseDown(from, MouseButton.Left, mods);
                    window.MouseMove(from + new Point(0, 24), mods | RawInputModifiers.LeftMouseButton);
                    window.MouseUp(from + new Point(0, 24), MouseButton.Left, mods);
                }
                string[] Expect(params string[] names) => names.Select(name => Path.Combine(root, name)).ToArray();

                DragFrom(Name("a.txt"));
                wait(() => started.Count == 1, "dragging a name starts a file drag");
                check(started[0].SequenceEqual(Expect("a.txt")) && !outline.IsVisible, "the drag carries the pressed file instead of drawing a rectangle");

                // No extension forces the hollow vector icon even on Windows.
                var icon = Row("bravo").GetVisualDescendants().OfType<FileIcon>().First();
                window.MouseDown(Name("a.txt"), MouseButton.Left);
                window.MouseUp(Name("a.txt"), MouseButton.Left);
                window.MouseDown(Name("bravo"), MouseButton.Left, RawInputModifiers.Control);
                window.MouseUp(Name("bravo"), MouseButton.Left, RawInputModifiers.Control);
                check(files.Selection.Count == 2, "two files selected before the drag");
                DragFrom(At(icon, icon.Bounds.Width / 2, icon.Bounds.Height / 2));
                wait(() => started.Count == 2, "dragging an icon starts a file drag");
                check(started[1].Order().SequenceEqual(Expect("a.txt", "bravo")) && files.Selection.Count == 2,
                    "dragging a selected row carries the whole selection");
                window.MouseDown(Name("bravo"), MouseButton.Left);
                window.MouseUp(Name("bravo"), MouseButton.Left);
                check(files.SelectedItems!.OfType<Entry>().Select(entry => entry.Name).SequenceEqual(["bravo"]),
                    "a click without a drag selects only that row");

                var blank = At(Row("c.txt"), 185, Row("c.txt").Bounds.Height / 2);
                window.MouseDown(blank, MouseButton.Left);
                window.MouseMove(blank + new Point(0, 24), RawInputModifiers.LeftMouseButton);
                check(outline.IsVisible && started.Count == 2, "dragging a row's blank space still draws the selection rectangle");
                window.MouseUp(blank + new Point(0, 24), MouseButton.Left);

                DataTransfer Paths(params string[] names)
                {
                    var data = new DataTransfer();
                    foreach (string path in Expect(names))
                    {
                        var item = new DataTransferItem();
                        item.Set(FileDrag.PathFormat, path);
                        data.Add(item);
                    }
                    return data;
                }
                void Drop(Point point, DataTransfer data, RawInputModifiers mods = RawInputModifiers.None, Action? hovering = null)
                {
                    window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy | DragDropEffects.Move, mods);
                    window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy | DragDropEffects.Move, mods);
                    hovering?.Invoke();
                    window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy | DragDropEffects.Move, mods);
                }

                var inboxRow = Row("Inbox");
                Drop(Name("Inbox"), Paths("a.txt"), hovering: () =>
                {
                    check(inboxRow.Classes.Contains("drop-target"), "the folder under the pointer is highlighted");
                    if (capture != null) ViewChecks.Save(window, capture, "file-drag");
                });
                wait(() => File.Exists(Path.Combine(inbox, "a.txt")) && !File.Exists(Path.Combine(root, "a.txt")), "a drop on a folder row moves the file");
                wait(() => status.Text == "Moved 1 item to Inbox." && files.ItemCount == 5, "the pane refreshes after the move");
                check(!inboxRow.Classes.Contains("drop-target"), "the highlight clears after the drop");

                Arranged(5);
                Drop(Name("Archive"), Paths("bravo"), RawInputModifiers.Control);
                wait(() => File.Exists(Path.Combine(archive, "bravo")) && File.Exists(Path.Combine(root, "bravo")), "Ctrl copies the dropped file");
                wait(() => status.Text == "Copied 1 item to Archive.", "copy status");

                Arranged(5);
                Drop(Name("Inbox"), Paths("Inbox"));
                Drop(Name("c.txt"), Paths("c.txt"));
                check(Directory.Exists(inbox) && File.Exists(Path.Combine(root, "c.txt")) && status.Text == "Copied 1 item to Archive.",
                    "a folder does not take itself, and a pane does not take its own files");
                var moveOnly = Paths("d.txt");
                window.DragDrop(Name("Archive"), RawDragEventType.DragEnter, moveOnly, DragDropEffects.Move, RawInputModifiers.Control);
                window.DragDrop(Name("Archive"), RawDragEventType.Drop, moveOnly, DragDropEffects.Move, RawInputModifiers.Control);
                Dispatcher.UIThread.RunJobs();
                check(File.Exists(Path.Combine(root, "d.txt")) && !File.Exists(Path.Combine(archive, "d.txt")),
                    "Ctrl never moves a file when the source offers only Move");

                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var other = Find<ListBox>("OtherFiles");
                var otherAddress = Find<TextBox>("OtherAddress");
                wait(() => otherAddress.Text == root, "the other pane opens");
                otherAddress.Focus();
                otherAddress.Text = archive;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() =>
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    return other.ItemCount == 1 && other.Bounds.Height > 0;
                }, "the other pane shows Archive");
                Drop(At(other, other.Bounds.Width / 2, other.Bounds.Height - 20), Paths("c.txt"));
                wait(() => File.Exists(Path.Combine(archive, "c.txt")) && other.ItemCount == 2 && files.ItemCount == 4,
                    "a drop on the other pane's blank space moves into its folder and refreshes both panes");

                var pins = Find<StackPanel>("Pins");
                Find<TextBox>("Address").Text = inbox;
                Find<TextBox>("Address").Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => files.ItemCount == 1, "Inbox opens");
                Find<Button>("PinButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Find<TextBox>("Address").Text = root;
                Find<TextBox>("Address").Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => files.ItemCount == 4, "the root opens again");
                var pin = pins.Children.OfType<Button>().Single(button => Equals(ToolTip.GetTip(button), inbox));
                wait(() =>
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    return pin.Bounds.Height > 0;
                }, "the pin is arranged");
                Drop(At(pin, pin.Bounds.Width / 2, pin.Bounds.Height / 2), Paths("d.txt"));
                wait(() => File.Exists(Path.Combine(inbox, "d.txt")) && files.ItemCount == 3, "a drop on a pinned folder moves the file there");

                void Open(string folder, int count)
                {
                    Find<TextBox>("Address").Text = folder;
                    Find<TextBox>("Address").Focus();
                    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                    wait(() => files.ItemCount == count, $"{Path.GetFileName(folder)} opens");
                    files.Focus();
                }
                Open(inbox, 2);
                var crumbs = Find<BreadcrumbBar>("Breadcrumbs");
                Button? parent = null;
                wait(() =>
                {
                    window.UpdateLayout();
                    using var frame = window.CaptureRenderedFrame();
                    parent = crumbs.IsEffectivelyVisible ? crumbs.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(button => Equals(ToolTip.GetTip(button), root)) : null;
                    return parent?.Bounds.Width > 0;
                }, "the parent folder breadcrumb is arranged");
                var data = new DataTransfer();
                var dragged = new DataTransferItem();
                dragged.Set(FileDrag.PathFormat, Path.Combine(inbox, "d.txt"));
                data.Add(dragged);
                Drop(At(parent!, parent!.Bounds.Width / 2, parent.Bounds.Height / 2), data,
                    hovering: () => check(parent.Classes.Contains("drop-target"), "the breadcrumb under the pointer is highlighted"));
                wait(() => File.Exists(Path.Combine(root, "d.txt")) && files.ItemCount == 1, "a drop on a parent breadcrumb moves the file up");
                check(!parent.Classes.Contains("drop-target"), "the breadcrumb highlight clears after the drop");

                Open(many, 80);
                var viewport = ((ScrollViewer)files.Scroll!).GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
                var viewer = (ScrollViewer)files.Scroll!;
                wait(() => viewport.Bounds.Height > 0 && viewer.Offset.Y == 0, "the long folder is arranged at the top");
                var bottom = At(viewport, 120, viewport.Bounds.Height - 6);
                var hover = Paths("c.txt");
                window.DragDrop(bottom, RawDragEventType.DragEnter, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
                window.DragDrop(bottom, RawDragEventType.DragOver, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
                wait(() =>
                {
                    // Executing a dispatcher job also promotes due timers in the headless loop.
                    Dispatcher.UIThread.Post(static () => { });
                    return viewer.Offset.Y > 60;
                }, "a drag held near the bottom edge scrolls the pane");
                window.DragDrop(bottom, RawDragEventType.DragLeave, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
                double stopped = viewer.Offset.Y;
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(150);
                Dispatcher.UIThread.RunJobs();
                check(viewer.Offset.Y == stopped, "the pane stops scrolling when the drag leaves");
                var top = At(viewport, 120, 4);
                window.DragDrop(top, RawDragEventType.DragEnter, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
                window.DragDrop(top, RawDragEventType.DragOver, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);
                wait(() =>
                {
                    Dispatcher.UIThread.Post(static () => { });
                    return viewer.Offset.Y < stopped;
                }, "a drag held near the top edge scrolls back up");
                window.DragDrop(top, RawDragEventType.DragLeave, hover, DragDropEffects.Copy | DragDropEffects.Move, RawInputModifiers.None);

                files.ItemsSource = new[] { new Entry("sftp://dev@server/home/project", true, 0, DateTime.Now) };
                Arranged(1);
                bool remoteCopy = false;
                window.PrimaryDrag.Run = (_, _, effects) =>
                {
                    remoteCopy = effects == DragDropEffects.Copy;
                    return Task.FromResult(DragDropEffects.None);
                };
                DragFrom(Name("project"));
                wait(() => remoteCopy, "a remote folder drag offers only copy");
                files.Focus();
                files.SelectedIndex = 0;
                window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
                wait(() => status.Text == "Paste in a local Ava Files folder.", "copy a remote folder to the clipboard");
                window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                wait(() => window.OwnedWindows.Any(), "remote folder deletion requires confirmation");
                var confirm = window.OwnedWindows.OfType<Window>().Single();
                check(confirm.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text!.Contains("dev@server") && t.Text.Contains("/home/project")) &&
                    confirm.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Cancel") && b.IsFocused),
                    "permanent SSH deletion shows the host and folder and defaults to Cancel");
                confirm.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => !window.OwnedWindows.Any(), "cancel remote deletion");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
