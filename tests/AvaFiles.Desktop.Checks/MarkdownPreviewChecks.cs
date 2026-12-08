using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaFiles.Desktop;
using MarkView.Avalonia;

static class MarkdownPreviewChecks
{
    internal static void Run(Action<Func<bool>, string> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-markdown-");
        var files = fixture.CreateSubdirectory("Project");
        const string markdown = """
            # Release notes

            This release improves **folder search** and adds a *read-only* document preview.

            ## What's new

            - Search filenames and contents from the same field.
            - Press `F6` to move focus to the preview.

            | Shortcut | Action |
            | --- | --- |
            | F4 | Expand preview |
            | F6 | Focus preview |

            ```sh
            ava-files .
            ```
            """;
        File.WriteAllText(Path.Combine(files.FullName, "Release notes.md"), markdown);
        File.WriteAllText(Path.Combine(files.FullName, "Notes.MARKDOWN"), "# Notes\n\n![Badge](https://example.invalid/badge.png)");
        File.WriteAllText(Path.Combine(files.FullName, "Notes.txt"), "Plain text");
        File.WriteAllText(Path.Combine(files.FullName, "Page.html"), "<h1>Page</h1>");
        using (var zip = ZipFile.Open(Path.Combine(files.FullName, "Docs.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("Guide.md").Open()))
            writer.Write("# ZIP guide\n\nRead-only article.");

        var window = new MainWindow(files.FullName, fixture.CreateSubdirectory("Settings").FullName);
        try
        {
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var list = Find<ListBox>("Files");
            var toggle = Find<ToggleButton>("RenderToggle");
            var rendered = Find<MarkdownViewer>("MarkdownView");
            var source = Find<TextEditor>("CodeView");
            var wrap = Find<ToggleButton>("WrapToggle");
            Select("Release notes.md");
            wait(() => source.IsVisible && toggle.IsVisible, "Markdown opens in source view");
            check(source.Text == markdown && wrap.IsVisible && toggle.IsChecked == false &&
                AutomationProperties.GetName(toggle) == "Render Markdown", "Markdown source and named toggle");

            window.UpdateLayout();
            Point ToggleCenter() => toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
            var center = ToggleCenter();
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            wait(() => rendered.IsVisible && HasClass("markdown-h1") && HasClass("markdown-table") && HasClass("markdown-code-block"),
                "the preview renders a heading, table and fenced code block");
            check(!source.IsVisible && !wrap.IsVisible && toggle.IsChecked == true &&
                Equals(ToolTip.GetTip(toggle), "Show Markdown source"), "rendered mode replaces source and hides the wrap control");
            window.UpdateLayout();
            var renderedCenter = ToggleCenter();
            check(Math.Abs(renderedCenter.X - center.X) <= 1 && Math.Abs(renderedCenter.Y - center.Y) <= 1,
                $"the toggle stays in place when Wrap disappears ({center} to {renderedCenter})");
            if (capture != null) ViewChecks.Save(window, capture, "markdown");

            Press(PhysicalKey.F6);
            wait(() => rendered.IsKeyboardFocusWithin, "F6 focuses rendered Markdown");
            Press(PhysicalKey.F6);
            wait(() => list.IsKeyboardFocusWithin, "F6 returns to the selected file");
            check((list.SelectedItem as Entry)?.Name == "Release notes.md", "changing modes preserves the selected file");

            Select("Notes.txt");
            wait(() => source.IsVisible && source.Text == "Plain text" && !toggle.IsVisible && !rendered.IsVisible,
                "plain text keeps its normal preview");
            Select("Page.html");
            wait(() => source.IsVisible && source.Text == "<h1>Page</h1>" && toggle.IsVisible, "HTML opens in source view with a render toggle");
            check(toggle.IsChecked == false && AutomationProperties.GetName(toggle) == "Render HTML" &&
                Equals(ToolTip.GetTip(toggle), "Show rendered HTML"), "HTML keeps its own mode and names its toggle");
            Select("Notes.MARKDOWN");
            wait(() => rendered.IsVisible && rendered.TableOfContents.SingleOrDefault()?.Text == "Notes" && HasClass("markdown-image-failed"),
                "the next Markdown file uses the chosen mode and shows an image placeholder");

            Select("Release notes.md");
            wait(() => rendered.IsVisible && rendered.TableOfContents.Any(entry => entry.Text == "Release notes"), "return to rendered release notes");
            Find<ToggleButton>("PinPreview").IsChecked = true;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => window.ActualThemeVariant == ThemeVariant.Light && Find<StackPanel>("DrawerNav").IsVisible && rendered.IsVisible,
                "rendered Markdown fits the compact light drawer");
            if (capture != null) ViewChecks.Save(window, capture, "markdown-compact");

            toggle.Focus();
            Press(PhysicalKey.Space);
            wait(() => source.IsVisible && toggle.IsFocused && wrap.IsVisible && !rendered.IsVisible && toggle.IsChecked == false,
                "Space returns to source while keeping focus on the toggle");
            if (capture != null) ViewChecks.Save(window, capture, "markdown-source");
            Press(PhysicalKey.Space);
            wait(() => rendered.IsVisible, "Space reopens rendered Markdown");

            var query = Find<TextBox>("Query");
            query.Focus();
            query.Text = "improves";
            Press(PhysicalKey.Enter);
            wait(() => list.Items.OfType<Entry>().Any(entry => entry.Line.HasValue), "find a text match in Markdown");
            list.SelectedItem = list.Items.OfType<Entry>().Single(entry => entry.Line.HasValue);
            wait(() => source.IsVisible && toggle.IsVisible && source.SelectedText == "improves", "a search hit opens source at the matching text");
            Find<Button>("ExitSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Select("Docs.zip");
            list.Focus();
            Press(PhysicalKey.Enter);
            Select("Guide.md");
            wait(() => rendered.IsVisible && rendered.TableOfContents.SingleOrDefault()?.Text == "ZIP guide", "render Markdown inside a ZIP");
            check(!Find<Button>("ExternalOpen").IsVisible, "the rendered ZIP member remains read-only");

            bool HasClass(string name) => rendered.GetVisualDescendants().Any(v => v.Classes.Contains(name));
            void Press(PhysicalKey key)
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
            }
            void Select(string name)
            {
                wait(() => list.Items.OfType<Entry>().Any(entry => entry.Name == name && !entry.Line.HasValue), $"{name} in the list");
                list.SelectedItem = list.Items.OfType<Entry>().Single(entry => entry.Name == name && !entry.Line.HasValue);
            }
        }
        finally
        {
            window.Close();
            fixture.Delete(recursive: true);
        }
    }
}
