using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class ClipboardChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-clipboard-");
        try
        {
            string primary = fixture.CreateSubdirectory("Primary").FullName;
            string secondary = fixture.CreateSubdirectory("Secondary").FullName;
            string source = Path.Combine(fixture.FullName, "Local source.txt");
            File.WriteAllText(source, "local");
            var window = new MainWindow(primary, fixture.CreateSubdirectory("Settings").FullName);
            try
            {
                window.Show();
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var other = Find<ListBox>("OtherFiles");
                var status = Find<TextBlock>("Status");
                void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
                void Put(params IStorageItem[] items)
                {
                    var data = new DataTransfer();
                    foreach (var item in items) data.Add(DataTransferItem.CreateFile(item));
                    var set = window.Clipboard!.SetDataAsync(data);
                    wait(() => set.IsCompleted, "clipboard data set");
                    set.GetAwaiter().GetResult();
                }
                void CtrlV(ListBox list)
                {
                    list.Focus();
                    Key(PhysicalKey.V, RawInputModifiers.Control);
                }
                var pasteButton = Find<Button>("PasteButton");
                Point PointAtPaste()
                {
                    var point = pasteButton.TranslatePoint(new Point(pasteButton.Bounds.Width / 2, pasteButton.Bounds.Height / 2), window)!.Value;
                    // The command bar rechecks the clipboard when the pointer enters it.
                    window.MouseMove(point + new Point(0, 200));
                    window.MouseMove(point);
                    return point;
                }
                void ClickPaste()
                {
                    var point = PointAtPaste();
                    wait(() => pasteButton.IsEnabled, "Paste enables when the clipboard holds files");
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
                void WaitForFile(ListBox list, string name) =>
                    wait(() => list.Items.OfType<Entry>().Any(entry => entry.Name == name), name);
                Window Conflict()
                {
                    wait(() => window.OwnedWindows.Any(w => w.Title == "Paste conflict" && w.IsVisible &&
                        w.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Skip") && b.Bounds.Width > 0)),
                        "paste conflict dialog arranged");
                    return window.OwnedWindows.Single(w => w.Title == "Paste conflict" && w.IsVisible);
                }
                void Click(Window dialog, Control control)
                {
                    Point point = default;
                    wait(() =>
                    {
                        dialog.UpdateLayout();
                        // Headless pointer input hit-tests the rendered scene.
                        using var frame = dialog.CaptureRenderedFrame();
                        if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), dialog) is not { } center)
                            return false;
                        point = center;
                        var hit = dialog.InputHitTest(point) as Visual;
                        return hit == control || hit?.GetVisualAncestors().Contains(control) == true;
                    }, "paste dialog control is ready for pointer input");
                    dialog.MouseMove(point);
                    dialog.MouseDown(point, MouseButton.Left);
                    dialog.MouseUp(point, MouseButton.Left);
                }
                void Choose(Window dialog, string choice) =>
                    Click(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, choice)));
                CheckBox ApplyToAll(Window dialog) =>
                    dialog.GetVisualDescendants().OfType<CheckBox>().Single(box => Equals(box.Content, "Apply to all"));
                void SaveConflict(Window dialog, string suffix)
                {
                    if (capture == null) return;
                    using var frame = dialog.CaptureRenderedFrame()!;
                    frame.Save(Path.ChangeExtension(capture, null) + "-" + suffix + ".png",
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }

                wait(() => status.Text == "0 items", "primary destination loaded");
                var cleared = window.Clipboard!.ClearAsync();
                wait(() => cleared.IsCompleted, "clipboard cleared");
                PointAtPaste();
                wait(() => !pasteButton.IsEnabled && (ToolTip.GetTip(pasteButton) as string)!.Contains("no files"),
                    "Paste is disabled and explains why while the clipboard has no files");
                var local = window.StorageProvider.TryGetFileFromPathAsync(source);
                wait(() => local.IsCompleted, "local clipboard source");
                var virtualFile = StreamFile.Create("Résumé.txt", () => new MemoryStream(Encoding.UTF8.GetBytes("from Explorer")));
                Put(local.GetAwaiter().GetResult()!, virtualFile);
                CtrlV(files);
                WaitForFile(files, "Résumé.txt");
                wait(() => ((StreamFile)(object)virtualFile).Disposed, "clipboard stream released");
                check(File.ReadAllText(Path.Combine(primary, "Résumé.txt")) == "from Explorer" &&
                      File.ReadAllText(Path.Combine(primary, "Local source.txt")) == "local" && File.Exists(source),
                    "pasting files with and without paths copies their bytes into the active folder");
                if (capture != null) ViewChecks.Save(window, capture, "clipboard-paste");

                Put(StreamFile.Create("Résumé.txt", () => throw new InvalidOperationException("Skipped a conflict after opening its source.")),
                    StreamFile.Create("After skip.txt", () => new MemoryStream([1])));
                ClickPaste();
                var conflict = Conflict();
                SaveConflict(conflict, "paste-conflict");
                check(conflict.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Skip")).IsFocused,
                    "Skip has initial focus");
                conflict.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                WaitForFile(files, "After skip.txt");
                wait(() => status.Text == "Skipped 1 item.", "skip continues the batch");
                check(File.ReadAllText(Path.Combine(primary, "Résumé.txt")) == "from Explorer", "skip keeps the existing file");

                Put(StreamFile.Create("Résumé.txt", () => new BrokenStream()));
                CtrlV(files);
                Choose(Conflict(), "Replace");
                wait(() => status.Text == "Clipboard stream interrupted.", "interrupted replacement reports failure");
                check(File.ReadAllText(Path.Combine(primary, "Résumé.txt")) == "from Explorer" && !Directory.EnumerateDirectories(primary).Any(),
                    "a failed replacement keeps the old file and removes the staged file");

                File.WriteAllText(source, "replaced local file");
                var localReplacement = window.StorageProvider.TryGetFileFromPathAsync(source);
                wait(() => localReplacement.IsCompleted, "local replacement file retrieved");
                Put(localReplacement.GetAwaiter().GetResult()!, StreamFile.Create("Résumé.txt", () => new MemoryStream(Encoding.UTF8.GetBytes("replaced stream"))));
                CtrlV(files);
                Choose(Conflict(), "Replace");
                var streamConflict = Conflict();
                check(streamConflict.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text!.Contains("Résumé.txt")),
                    "a mixed batch prompts for each conflict");
                Choose(streamConflict, "Replace");
                wait(() => status.Text == "3 items" && File.ReadAllText(Path.Combine(primary, "Résumé.txt")) == "replaced stream",
                    "replacement batch completed");
                check(File.ReadAllText(Path.Combine(primary, "Local source.txt")) == "replaced local file" && File.Exists(source),
                    "Replace copies a local file and keeps its source");

                Put(StreamFile.Create("Résumé.txt", () => throw new InvalidOperationException("Skipped a conflict after opening its source.")),
                    StreamFile.Create("Local source.txt", () => throw new InvalidOperationException("Skipped a later conflict after opening its source.")),
                    StreamFile.Create("After skip all.txt", () => new MemoryStream([2])));
                CtrlV(files);
                var skipAll = Conflict();
                var skipAllBox = ApplyToAll(skipAll);
                check(skipAllBox.IsChecked == false && skipAllBox.Focus(), "Apply to all starts unchecked and can take keyboard focus");
                skipAll.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                skipAll.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
                check(skipAllBox.IsChecked == true, "Space checks Apply to all");
                Choose(skipAll, "Skip");
                wait(() => status.Text == "Skipped 2 items.", "skip all continues the batch without another prompt");
                check(File.Exists(Path.Combine(primary, "After skip all.txt")) &&
                      File.ReadAllText(Path.Combine(primary, "Résumé.txt")) == "replaced stream" &&
                      File.ReadAllText(Path.Combine(primary, "Local source.txt")) == "replaced local file",
                    "skip all preserves both existing files and copies a new one");

                var sameSource = window.StorageProvider.TryGetFileFromPathAsync(Path.Combine(primary, "After skip.txt"));
                wait(() => sameSource.IsCompleted, "same-folder source retrieved");
                Put(StreamFile.Create("Résumé.txt", () => new MemoryStream([3])), sameSource.GetAwaiter().GetResult()!,
                    StreamFile.Create("Local source.txt", () => new MemoryStream([4])));
                CtrlV(files);
                var replaceAll = Conflict();
                var replaceAllBox = ApplyToAll(replaceAll);
                check(replaceAllBox.IsChecked == false, "Apply to all resets for the next paste");
                Click(replaceAll, replaceAllBox);
                check(replaceAllBox.IsChecked == true, "click checks Apply to all");
                SaveConflict(replaceAll, "paste-conflict-apply-to-all");
                Choose(replaceAll, "Replace");
                var protectedConflict = Conflict();
                check(!protectedConflict.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Replace")),
                    "replace all still prompts for protected conflicts");
                Choose(protectedConflict, "Skip");
                wait(() => status.Text == "Skipped 1 item.", "replace all resumes after the protected item");
                check(File.ReadAllBytes(Path.Combine(primary, "Résumé.txt")).SequenceEqual(new byte[] { 3 }) &&
                      File.ReadAllBytes(Path.Combine(primary, "Local source.txt")).SequenceEqual(new byte[] { 4 }) &&
                      File.ReadAllBytes(Path.Combine(primary, "After skip.txt")).SequenceEqual(new byte[] { 1 }),
                    "replace all applies to both eligible files and preserves the protected one");

                string laterSource = Path.Combine(fixture.FullName, "After cancel.txt");
                File.WriteAllText(laterSource, "later local file");
                var laterLocal = window.StorageProvider.TryGetFileFromPathAsync(laterSource);
                wait(() => laterLocal.IsCompleted, "later clipboard file retrieved");
                Put(StreamFile.Create("Résumé.txt", () => new MemoryStream()), laterLocal.GetAwaiter().GetResult()!);
                CtrlV(files);
                Conflict().KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => status.Text == "Paste canceled.", "Escape cancels the batch");
                check(!File.Exists(Path.Combine(primary, "After cancel.txt")) &&
                    File.ReadAllBytes(Path.Combine(primary, "Résumé.txt")).SequenceEqual(new byte[] { 3 }),
                    "cancel keeps the destination and stops the batch");

                Put(StreamFile.Create("../escaped.txt", () => throw new InvalidOperationException("invalid names must be rejected before opening the source")));
                CtrlV(files);
                wait(() => status.Text == "Enter a single file or folder name.", "reject paths supplied by the clipboard");
                check(!File.Exists(Path.Combine(fixture.FullName, "escaped.txt")), "paste stays inside the destination");

                Put(StreamFile.Create("Incomplete.txt", () => new BrokenStream()));
                CtrlV(files);
                wait(() => status.Text == "Clipboard stream interrupted.", "interrupted paste reports failure");
                check(!File.Exists(Path.Combine(primary, "Incomplete.txt")) && !Directory.EnumerateDirectories(primary).Any(),
                    "interrupted paste removes the staged file");

                window.Width = 860;
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => window.Bounds.Width == 860 && other.ItemCount == 4 && other.IsEnabled, "compact split pane loaded");
                var address = Find<TextBox>("OtherAddress");
                address.Focus();
                address.Text = secondary;
                Key(PhysicalKey.Enter);
                wait(() => other.ItemCount == 0 && other.IsEnabled && address.Text == secondary, "secondary destination loaded");
                Put(StreamFile.Create("Right pane.txt", () => new MemoryStream([1, 2, 3])));
                CtrlV(other);
                WaitForFile(other, "Right pane.txt");
                check(File.ReadAllBytes(Path.Combine(secondary, "Right pane.txt")).SequenceEqual(new byte[] { 1, 2, 3 }) &&
                    !File.Exists(Path.Combine(primary, "Right pane.txt")) && other.IsKeyboardFocusWithin,
                    "secondary paste uses the secondary destination and keeps focus there");
                if (capture != null) ViewChecks.Save(window, capture, "clipboard-paste-compact");
                var rightReplacement = StreamFile.Create("Right pane.txt", () => new MemoryStream([4, 5, 6]));
                Put(rightReplacement);
                CtrlV(other);
                var rightConflict = Conflict();
                SaveConflict(rightConflict, "paste-conflict-compact");
                Choose(rightConflict, "Replace");
                wait(() => !rightConflict.IsVisible, "secondary conflict dialog closes after Replace");
                wait(() => ((StreamFile)(object)rightReplacement).Disposed, "secondary replacement finished");
                check(File.ReadAllBytes(Path.Combine(secondary, "Right pane.txt")).SequenceEqual(new byte[] { 4, 5, 6 }),
                    $"secondary replace uses the secondary folder. Status was “{status.Text}”.");
                wait(() => other.IsKeyboardFocusWithin, "secondary paste restores focus after the conflict dialog");

                string rightFile = Path.Combine(secondary, "Right pane.txt");
                string leftFile = Path.Combine(primary, "Right pane.txt");
                other.SelectedIndex = 0;
                other.Focus();
                Key(PhysicalKey.X, RawInputModifiers.Control);
                wait(() => other.SelectedItem is Entry { IsCut: true }, "cut in the split pane");
                Key(PhysicalKey.Escape);
                wait(() => other.SelectedItem is Entry { IsCut: false }, "Esc ends the split pane cut");
                CtrlV(files);
                WaitForFile(files, "Right pane.txt");
                wait(() => other.IsEnabled, "split pane refreshed after paste");
                check(File.Exists(rightFile) && File.ReadAllBytes(leftFile).SequenceEqual(File.ReadAllBytes(rightFile)),
                    "pasting after Esc in the split pane copies the file and keeps the original");
                File.WriteAllText(leftFile, "existing");
                other.SelectedIndex = 0;
                other.Focus();
                Key(PhysicalKey.X, RawInputModifiers.Control);
                wait(() => status.Text!.StartsWith("Cut 1"), "cut is ready to paste");
                check(other.Items.OfType<Entry>().Single().IsCut && other.Items.OfType<Entry>().Single().CutOpacity < 1,
                    "a cut item is dimmed until it is pasted");
                if (capture != null) ViewChecks.Save(window, capture, "cut-dimmed");
                CtrlV(files);
                Choose(Conflict(), "Skip");
                wait(() => status.Text == "Skipped 1 item.", "cut conflict can be skipped");
                check(File.Exists(rightFile) && File.ReadAllText(leftFile) == "existing", "skipping a cut keeps both files");
                CtrlV(files);
                Choose(Conflict(), "Replace");
                wait(() => !File.Exists(rightFile) && other.ItemCount == 0, "cut replacement refreshes both panes");
                check(File.ReadAllBytes(leftFile).SequenceEqual(new byte[] { 4, 5, 6 }), "Replace moves the cut file over the destination");
                check(!files.Items.OfType<Entry>().Single(entry => entry.Name == "Right pane.txt").IsCut, "the moved file is not dimmed");

                files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "Right pane.txt");
                files.Focus();
                Key(PhysicalKey.X, RawInputModifiers.Control);
                wait(() => files.Items.OfType<Entry>().Single(entry => entry.Name == "Right pane.txt").IsCut, "cut dims the row");
                Key(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => !files.Items.OfType<Entry>().Single(entry => entry.Name == "Right pane.txt").IsCut, "Esc ends the cut");

                files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "Right pane.txt");
                files.Focus();
                Key(PhysicalKey.C, RawInputModifiers.Control);
                wait(() => status.Text!.StartsWith("Copied 1"), "same-folder copy is ready to paste");
                CtrlV(files);
                var sameFile = Conflict();
                check(!sameFile.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Replace")),
                    "pasting a file onto itself offers only Skip and Cancel");
                Choose(sameFile, "Skip");
                wait(() => status.Text == "Skipped 1 item.", "same-folder conflict can be skipped");
                check(File.ReadAllBytes(leftFile).SequenceEqual(new byte[] { 4, 5, 6 }), "same-folder conflict keeps the file");

                // A cut from another Ava Files process has a marker but no matching local cut state.
                string foreignSource = Path.Combine(secondary, "Cut in another process.txt");
                string foreignTarget = Path.Combine(primary, Path.GetFileName(foreignSource));
                File.WriteAllText(foreignSource, "cut in another process");
                var foreignFile = window.StorageProvider.TryGetFileFromPathAsync(foreignSource);
                wait(() => foreignFile.IsCompleted, "foreign cut source retrieved");
                var foreignCut = new DataTransfer();
                var foreignItem = DataTransferItem.CreateFile(foreignFile.GetAwaiter().GetResult()!);
                foreignItem.Set(DataFormat.CreateStringApplicationFormat("avafiles-cut"), Guid.NewGuid().ToString("N"));
                foreignCut.Add(foreignItem);
                var foreignSet = window.Clipboard!.SetDataAsync(foreignCut);
                wait(() => foreignSet.IsCompleted, "foreign cut placed on the clipboard");
                foreignSet.GetAwaiter().GetResult();
                CtrlV(files);
                wait(() => File.Exists(foreignTarget) && !File.Exists(foreignSource), "paste moves a file cut in another process");
                wait(() => !pasteButton.IsEnabled, "a completed cut consumes the clipboard contents");
                check(File.ReadAllText(foreignTarget) == "cut in another process", "paste preserves the moved file contents");

                if (OperatingSystem.IsWindows())
                {
                    // Explorer publishes the operation as a DWORD in Preferred DropEffect.
                    var dropEffect = DataFormat.CreateBytesPlatformFormat("Preferred DropEffect");
                    foreach (var (name, effect, move) in new[]
                    {
                        ("Explorer cut.txt", new byte[] { 2, 0, 0, 0 }, true),
                        ("Explorer copy.txt", new byte[] { 1, 0, 0, 0 }, false),
                        ("Incomplete effect.txt", new byte[] { 2 }, false)
                    })
                    {
                        string original = Path.Combine(fixture.FullName, name);
                        string target = Path.Combine(move ? secondary : primary, name);
                        File.WriteAllText(original, name);
                        var storage = window.StorageProvider.TryGetFileFromPathAsync(original);
                        wait(() => storage.IsCompleted, "Explorer clipboard source retrieved");
                        var item = DataTransferItem.CreateFile(storage.GetAwaiter().GetResult()!);
                        item.Set(dropEffect, effect);
                        var payload = new DataTransfer();
                        payload.Add(item);
                        var set = window.Clipboard!.SetDataAsync(payload);
                        wait(() => set.IsCompleted, "Explorer clipboard payload set");
                        set.GetAwaiter().GetResult();
                        (move ? other : files).Focus();
                        ClickPaste();
                        WaitForFile(move ? other : files, name);
                        check(File.ReadAllText(target) == name && File.Exists(original) != move,
                            $"{name} reaches the chosen pane and removes the source only for a valid cut");
                    }
                }
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }

    // Avalonia restricts direct implementations of the storage interfaces in its reference assembly.
    public class StreamFile : DispatchProxy
    {
        string name = "";
        Func<Stream> open = null!;
        public bool Disposed { get; private set; }

        internal static IStorageFile Create(string name, Func<Stream> open)
        {
            var file = Create<IStorageFile, StreamFile>();
            var proxy = (StreamFile)(object)file;
            proxy.name = name;
            proxy.open = open;
            return file;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "get_Name": return name;
                case "get_Path": return new Uri("virtual-file:///fixture");
                case nameof(IStorageFile.OpenReadAsync): return Task.FromResult(open());
                case nameof(IDisposable.Dispose): Disposed = true; return null;
                default: throw new NotSupportedException(method?.Name);
            }
        }
    }

    sealed class BrokenStream : MemoryStream
    {
        public override void CopyTo(Stream destination, int bufferSize)
        {
            destination.WriteByte(1);
            throw new IOException("Clipboard stream interrupted.");
        }
        // The in-app copy reads in chunks to report progress.
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Clipboard stream interrupted.");
        public override int Read(Span<byte> buffer) => throw new IOException("Clipboard stream interrupted.");
    }
}
