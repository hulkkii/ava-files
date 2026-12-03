using Avalonia.Controls;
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
            project.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(project.FullName, "b.cs"), "class B {}");
            File.WriteAllText(Path.Combine(project.FullName, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(project.FullName, ".hidden"), "hidden");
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
                var contents = Find<ItemsControl>("FolderContents");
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

                Select("Project");
                Expect(() => preview.IsEffectivelyVisible && summary.Text == "1 folder · 3 files", "folder summary counts visible children");
                check(contents.Items.OfType<Entry>().Select(entry => entry.Name).SequenceEqual(["src", "a.txt", "b.cs", "README.md"]),
                    "folder contents list folders first, then names");
                check(Find<TextBlock>("FolderDetail").Text!.StartsWith("45 B in files"), "folder detail sums file sizes");
                check(!Find<TextBlock>("FolderMore").IsVisible && Equals(Find<Button>("ExternalOpen").Content, "Open folder"),
                    "a short folder has no overflow note and offers Open folder");
                check(!Find<TextBlock>("PreviewText").IsVisible, "the folder preview replaces the placeholder text");
                check(Find<StackPanel>("ReadmeSection").IsVisible && Find<TextBlock>("ReadmeName").Text == "README.md" &&
                    Find<SelectableTextBlock>("ReadmeText").Text == "# Project\n\nBuild with dotnet.", "the folder README appears below its contents");
                wait(() => Find<TextBlock>("FolderGit").IsVisible && Find<TextBlock>("FolderGit").Text == "4 changed files in Git",
                    "the folder preview counts untracked and changed files below the folder");
                if (capture != null) ViewChecks.Save(window, capture, "folder-preview");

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
                check(contents.Items.OfType<Entry>().Select(entry => entry.Name).SequenceEqual(["docs", "notes.txt", "README.md"]) &&
                    Find<TextBlock>("FolderDetail").Text!.StartsWith("18 B uncompressed") &&
                    Find<SelectableTextBlock>("ReadmeText").Text == "# Archive" && Equals(Find<Button>("ExternalOpen").Content, "Browse ZIP"),
                    "a ZIP preview lists members, reads its README, and offers Browse ZIP");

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
