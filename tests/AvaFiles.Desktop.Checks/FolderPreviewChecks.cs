using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class FolderPreviewChecks
{
    /// <summary>Checks the folder summary, the capped contents list, and the empty-folder state in the preview pane.</summary>
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-folder-preview-");
        try
        {
            string root = fixture.CreateSubdirectory("Root").FullName;
            var project = Directory.CreateDirectory(Path.Combine(root, "Project"));
            var source = project.CreateSubdirectory("src");
            source.CreateSubdirectory("Internal");
            string nested = Path.Combine(source.FullName, "Main.cs");
            File.WriteAllText(nested, "class Program {}");
            File.WriteAllText(Path.Combine(source.FullName, "Internal", "Helper.cs"), "class Helper {}");
            File.WriteAllText(Path.Combine(project.FullName, "b.cs"), "class B {}");
            File.WriteAllText(Path.Combine(project.FullName, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(project.FullName, ".hidden"), "hidden");
            if (OperatingSystem.IsWindows()) File.SetAttributes(Path.Combine(project.FullName, ".hidden"), FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(project.FullName, "README.md"), "# Project\n\nBuild with dotnet.\n");
            var large = Directory.CreateDirectory(Path.Combine(root, "Large"));
            for (int i = 0; i < 205; i++) File.WriteAllText(Path.Combine(large.FullName, $"file {i:000}.txt"), "");
            Directory.CreateDirectory(Path.Combine(root, "Empty"));
            using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(root, "bundle.zip"), System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var (name, text) in new[] { ("docs/guide.md", "guide"), ("notes.txt", "zip notes"), ("README.md", "# Archive") })
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
            }

            using (var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "init -q") { WorkingDirectory = root })!)
            { git.WaitForExit(); check(git.ExitCode == 0, "folder preview repository"); }

            var window = new MainWindow(root, fixture.CreateSubdirectory("Settings").FullName) { Width = 1280, Height = 720 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var preview = Find<ScrollViewer>("FolderPreview");
                var summary = Find<TextBlock>("FolderSummary");
                var contents = Find<TreeView>("FolderContents");
                var menu = contents.ContextMenu!;
                wait(() => files.ItemCount == 4, "folder preview fixture loaded");
                void Select(string name)
                {
                    files.SelectedItems?.Clear();
                    files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == name);
                }
                void Expect(Func<bool> ready, string label)
                {
                    try { wait(ready, label); }
                    catch (TimeoutException ex)
                    {
                        throw new InvalidOperationException($"{label}. Summary: {summary.Text}, preview: {preview.IsVisible}, inspector: {Find<Border>("Inspector").IsVisible}, " +
                            $"name: {Find<TextBlock>("PreviewName").Text}, message: {Find<TextBlock>("PreviewText").Text} ({Find<TextBlock>("PreviewText").IsVisible}), " +
                            $"selected: {(files.SelectedItem as Entry)?.Name} of {files.SelectedItems?.Count}, status: {Find<TextBlock>("Status").Text}", ex);
                    }
                }
                static IEnumerable<TreeViewItem> Children(ItemsControl parent) => parent.Items.OfType<TreeViewItem>().Where(node => node.Header is Entry);
                static string[] Names(ItemsControl parent) => Children(parent).Select(node => ((Entry)node.Header!).Name).ToArray();
                static TreeViewItem Node(ItemsControl parent, string name) => Children(parent).Single(node => ((Entry)node.Header!).Name == name);
                void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPressQwerty(key, modifiers);
                    window.KeyReleaseQwerty(key, modifiers);
                }
                void MenuCommand(string label) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                void Click(Control control)
                {
                    wait(() => control.IsEffectivelyVisible && control.Bounds.Width > 0, "pointer target is arranged");
                    var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                }

                Select("Project");
                Expect(() => preview.IsEffectivelyVisible && summary.Text == "1 folder · 3 files", "folder summary counts visible children");
                check(Names(contents).SequenceEqual(["src", "a.txt", "b.cs", "README.md"]),
                    "folder contents list folders first, then names");
                check(Find<TextBlock>("FolderDetail").Text!.StartsWith("45 B in files"), "folder detail sums file sizes");
                check(!Find<TextBlock>("FolderMore").IsVisible && Equals(Find<Button>("ExternalOpen").Content, "Open folder"),
                    "a short folder has no overflow note and offers Open folder");
                check(!Find<TextBlock>("PreviewText").IsVisible, "the folder preview replaces the placeholder text");
                check(Find<StackPanel>("ReadmeSection").IsVisible && Find<TextBlock>("ReadmeName").Text == "README.md" &&
                    Find<SelectableTextBlock>("ReadmeText").Text == "# Project\n\nBuild with dotnet.", "the folder README appears below its contents");
                wait(() => Find<TextBlock>("FolderGit").IsVisible && Find<TextBlock>("FolderGit").Text == "6 changed files in Git",
                    "the folder preview counts untracked and changed files below the folder");
                var branch = Node(contents, "src");
                check(!Children(branch).Any(), "a collapsed branch has not read its children");
                files.Focus();
                Key(PhysicalKey.F6);
                wait(() => branch.IsKeyboardFocusWithin, "F6 moves focus from the list to the tree");
                Key(PhysicalKey.ArrowRight);
                wait(() => branch.IsExpanded && Names(branch).SequenceEqual(["Internal", "Main.cs"]), "Right expands the first folder and reads its children");
                var child = Node(branch, "Main.cs");
                var label = child.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block => block.Text == "Main.cs");
                wait(() => (label ??= child.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(block => block.Text == "Main.cs"))?.Bounds.Width > 0,
                    "the nested file is arranged");
                var nameLabel = label!;
                var point = nameLabel.TranslatePoint(new Point(8, nameLabel.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Expect(() => menu.IsOpen && ReferenceEquals(contents.SelectedItem, child), "right-click opens the nested item's menu");
                check((files.SelectedItem as Entry)?.FullPath == project.FullName && Find<TextBox>("Address").Text == root,
                    "the tree selection does not change the main list or address");
                if (capture != null)
                {
                    using var frame = TopLevel.GetTopLevel(menu)!.CaptureRenderedFrame()!;
                    frame.Save(Path.ChangeExtension(capture, null) + "-folder-tree-menu.png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
                MenuCommand("Copy relative path and line   Ctrl+Shift+C");
                menu.Close();
                var clipboard = window.Clipboard!.TryGetTextAsync();
                wait(() => clipboard.IsCompleted, "read the item copied from the tree");
                check(clipboard.GetAwaiter().GetResult() == Path.GetRelativePath(root, nested), "the shared context command uses the nested file path");

                Click(Find<Button>("RefreshButton"));
                wait(() => Find<TextBlock>("Status").Text == "4 items" && ReferenceEquals(contents.SelectedItem, child) &&
                    Find<TextBlock>("SelectionCount").Text == "Preview · 1 selected" && Find<StackPanel>("SelectionBar").IsVisible,
                    "clicking Refresh preserves the active tree selection");

                var toolbarDelete = Find<StackPanel>("SelectionActions").GetVisualDescendants().OfType<Button>()
                    .Single(button => Equals(button.Content, "Delete…"));
                Click(toolbarDelete);
                static bool IsDeleteDialog(Window dialog) => dialog.IsVisible && dialog.Title is "Delete items" or "Delete permanently";
                wait(() => window.OwnedWindows.Any(IsDeleteDialog),
                    "toolbar Delete opens a confirmation for the tree item");
                var delete = window.OwnedWindows.Single(IsDeleteDialog);
                check(delete.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text?.Contains(nested) == true),
                    "toolbar Delete targets the nested file instead of the preview root");
                delete.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Cancel"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var cleared = window.Clipboard!.ClearAsync();
                wait(() => cleared.IsCompletedSuccessfully && !menu.IsOpen, "the context menu closed and clipboard was cleared");
                Click(Find<Button>("GoToButton"));
                var pickerQuery = Find<TextBox>("PickerQuery");
                wait(() => pickerQuery.IsKeyboardFocusWithin, "the picker takes keyboard focus");
                pickerQuery.Text = ">copy relative path and line";
                wait(() => Find<ListBox>("PickerList").SelectedItem?.ToString() == "Copy relative path and line", "tree command in the picker");
                Key(PhysicalKey.Enter);
                Expect(() => child.IsKeyboardFocusWithin, "picker restores focus to the nested file");
                var pickerClipboard = window.Clipboard.TryGetTextAsync();
                wait(() => pickerClipboard.IsCompleted, "read the file path copied by the picker");
                check(pickerClipboard.GetAwaiter().GetResult() == Path.GetRelativePath(root, nested), "picker commands target the tree selection");

                child.Focus();
                Key(PhysicalKey.F10, RawInputModifiers.Shift);
                wait(() => menu.IsOpen, "Shift+F10 opens the nested item's menu");
                MenuCommand("Rename");
                menu.Close();
                wait(() => window.OwnedWindows.Any(dialog => dialog.Title == "Rename"), "the nested Rename dialog opens");
                var rename = window.OwnedWindows.Single(dialog => dialog.Title == "Rename");
                var input = rename.GetVisualDescendants().OfType<TextBox>().Single();
                check(input.Text == "Main.cs", "Rename receives the nested file");
                input.Text = "Renamed.cs";
                rename.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Rename"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(() => branch.IsExpanded && Names(branch).Contains("Renamed.cs"), "renaming refreshes the expanded branch in place");
                check(File.Exists(Path.Combine(source.FullName, "Renamed.cs")) && !File.Exists(nested) && Directory.Exists(project.FullName),
                    "Rename changes only the nested file");

                var subfolder = Node(branch, "Internal");
                ToggleButton Chevron(TreeViewItem node) => node.GetVisualDescendants().OfType<ToggleButton>()
                    .First(control => control.Name == "PART_ExpandCollapseChevron");
                var arrow = Chevron(branch);
                static double LabelX(TreeViewItem node, string name, Control relativeTo) => node.GetVisualDescendants().OfType<TextBlock>()
                    .First(control => control.Text == name).TranslatePoint(default, relativeTo)!.Value.X;
                double arrowX = arrow.TranslatePoint(default, preview)!.Value.X;
                double folderNameX = LabelX(branch, "src", preview);
                double fileNameX = LabelX(Node(contents, "a.txt"), "a.txt", preview);
                check(arrowX <= 17 && folderNameX - (arrowX + arrow.Bounds.Width) <= 6 && Math.Abs(folderNameX - fileNameX) <= 1,
                    $"the root chevron replaces the folder icon and names align: chevron {arrowX}, folder {folderNameX}, file {fileNameX}");
                var subArrow = Chevron(subfolder);
                Click(subArrow);
                wait(() => subfolder.IsExpanded && Names(subfolder).SequenceEqual(["Helper.cs"]), "a second level expands using its chevron");
                if (capture != null) ViewChecks.Save(window, capture, "folder-preview");
                Find<ToggleButton>("PinPreview").IsChecked = true;
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => window.ActualThemeVariant == ThemeVariant.Light && Find<StackPanel>("DrawerNav").IsVisible && subfolder.IsEffectivelyVisible,
                    "the tree remains expanded in the compact light drawer");
                if (capture != null) ViewChecks.Save(window, capture, "folder-preview-compact");
                var helper = Node(subfolder, "Helper.cs");
                Click(subArrow);
                wait(() => !subfolder.IsExpanded, "collapse the second-level branch");
                File.WriteAllText(Path.Combine(source.FullName, "Internal", "New.cs"), "class New {}");
                subfolder.IsExpanded = true;
                contents.SelectedItem = helper;
                check(!Find<StackPanel>("SelectionBar").IsVisible, "cached children cannot be acted on while a reopened branch is reading");
                wait(() => subfolder.IsExpanded && Names(subfolder).SequenceEqual(["Helper.cs", "New.cs"]),
                    "reopening a branch reads files added while it was closed");

                contents.SelectedItem = helper;
                helper.Focus();
                Key(PhysicalKey.F6);
                wait(() => files.IsKeyboardFocusWithin, "F6 returns to the main list");
                Directory.Move(Path.Combine(source.FullName, "Internal"), Path.Combine(source.FullName, "Shared"));
                Key(PhysicalKey.F5);
                wait(() => Names(branch).Contains("Shared") && !Names(branch).Contains("Internal"), "refresh removes the old branch");
                Key(PhysicalKey.F6);
                wait(() => branch.IsKeyboardFocusWithin && !ReferenceEquals(contents.SelectedItem, helper),
                    "F6 selects an attached row after a branch is removed");

                Select("Large");
                Expect(() => summary.Text == "205 files" && contents.ItemCount == 200, "a large folder shows the first 200 entries");
                check(!Find<StackPanel>("ReadmeSection").IsVisible, "a folder without a README hides the README section");
                check(Find<TextBlock>("FolderMore").IsVisible && Find<TextBlock>("FolderMore").Text!.StartsWith("Showing 200 of 205"),
                    "a large folder explains the cap");

                Select("Empty");
                Expect(() => summary.Text == "Empty folder" && contents.ItemCount == 0 && !Find<TextBlock>("FolderDetail").Text!.Contains("in files"),
                    "an empty folder says so");
                check(!Find<TextBlock>("FolderGit").IsVisible, "a folder without changes has no Git line");

                Select("bundle.zip");
                Expect(() => summary.Text == "1 folder · 2 files", "a ZIP file previews its top level");
                check(Names(contents).SequenceEqual(["docs", "notes.txt", "README.md"]) &&
                    Find<TextBlock>("FolderDetail").Text!.StartsWith("18 B uncompressed") &&
                    Find<SelectableTextBlock>("ReadmeText").Text == "# Archive" && Equals(Find<Button>("ExternalOpen").Content, "Browse ZIP"),
                    "a ZIP preview lists members, reads its README, and offers Browse ZIP");
                var docs = Node(contents, "docs");
                files.Focus();
                Key(PhysicalKey.F6);
                wait(() => docs.IsKeyboardFocusWithin && ReferenceEquals(contents.SelectedItem, docs), "F6 selects the first ZIP branch");
                Key(PhysicalKey.ArrowRight);
                wait(() => docs.IsExpanded && Names(docs).SequenceEqual(["guide.md"]), "a ZIP subfolder expands inline");
                Key(PhysicalKey.ArrowDown);
                var guide = Node(docs, "guide.md");
                wait(() => guide.IsKeyboardFocusWithin && ReferenceEquals(contents.SelectedItem, guide), "Down selects the nested ZIP member");
                Key(PhysicalKey.F10, RawInputModifiers.Shift);
                wait(() => menu.IsOpen, "a ZIP member has a keyboard context menu");
                check(menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).All(item => item.Header as string is not ("Cut" or "Rename" or "Delete…")),
                    "ZIP member context menus hide file changes");
                check(!Find<StackPanel>("SelectionBar").IsVisible, "a ZIP member cannot expose toolbar mutations against the archive");
                menu.Close();

                Select("Project");
                Expect(() => summary.Text == "1 folder · 3 files", "selection returns to the project folder");
                Find<Button>("ExternalOpen").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                wait(() => Find<TextBox>("Address").Text == project.FullName && files.ItemCount == 4, "Open folder browses into the folder");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
