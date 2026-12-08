using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaFiles.Core;
using AvaFiles.Desktop;

static class GitDiffChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-diff-checks-");
        var repo = fixture.CreateSubdirectory("worktree").FullName;
        var settings = fixture.CreateSubdirectory("settings").FullName;
        try
        {
            string path = Path.Combine(repo, "example.cs");
            Git("init", "-q");
            File.WriteAllText(path, "class Example\n{\n    public string Name = \"baseline\";\n}\n");
            Git("add", "--", "example.cs");
            Git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-qm", "Base");
            File.WriteAllText(path, "class Example\n{\n    public string Name = \"staged\";\n}\n");
            Git("add", "--", "example.cs");
            File.WriteAllText(path, "class Example\n{\n    public string Name = \"working\";\n    public string Version = \"2\";\n}\n");
            string otherFolder = Directory.CreateDirectory(Path.Combine(repo, "assets")).FullName;
            File.WriteAllText(Path.Combine(otherFolder, "different.txt"), "right pane diff\n");

            var window = new MainWindow(repo, settings) { Width = 1280, Height = 720 };
            // A tooltip opened by hovering one preview button can cover the next one in the headless overlay.
            ToolTip.SetServiceEnabled(window, false);
            window.Show();
            ViewChecks.SetPreview(window, true);
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPressQwerty(key, modifiers);
                    window.KeyReleaseQwerty(key, modifiers);
                }
                void Click(Button button)
                {
                    Point center = default;
                    string? hit = null;
                    try
                    {
                    wait(() =>
                    {
                        // Headless pointer input hit-tests the rendered scene, which can lag behind layout.
                        window.UpdateLayout();
                        using var frame = window.CaptureRenderedFrame();
                        if (button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is not { } point)
                            return false;
                        center = point;
                        var target = window.InputHitTest(center) as Visual;
                        hit = target == null ? "nothing" : string.Join(" < ", target.GetVisualAncestors().Prepend(target).Take(4)
                            .Select(v => $"{v.GetType().Name}{(v is Control { Name: { } n } ? "#" + n : "")}"));
                        return target == button || target?.GetVisualAncestors().Contains(button) == true;
                    }, $"pointer can reach {button.Content}");
                    }
                    // Say what covered the button, so a failure on CI can be diagnosed.
                    catch (TimeoutException ex)
                    {
                        var target = window.InputHitTest(center) as Visual;
                        string owner = target?.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Name is { Length: > 0 })?.Name ?? "none";
                        var inspector = window.FindControl<Border>("Inspector")!;
                        throw new TimeoutException($"{ex.Message} (the pointer hit {hit} in {owner} at {center}; inspector visible {inspector.IsVisible} " +
                            $"at {inspector.TranslatePoint(default, window)} width {inspector.Bounds.Width}, toggle {window.FindControl<ToggleButton>("InspectorToggle")!.IsChecked}, " +
                            $"button visible {button.IsEffectivelyVisible}, selected {string.Join("|", window.FindControl<ListBox>("Files")!.SelectedItems!.OfType<Entry>().Select(e => e.Name))}, window {window.Bounds.Width})", ex);
                    }
                    window.MouseMove(center);
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                }

                var files = Find<ListBox>("Files");
                var code = Find<AvaloniaEdit.TextEditor>("CodeView");
                var diff = Find<ToggleButton>("DiffPreviewMode");
                var staged = Find<ToggleButton>("StagedDiffMode");
                var unstaged = Find<ToggleButton>("UnstagedDiffMode");
                wait(() => files.Items.OfType<Entry>().Any(entry => entry.Git is { Index: 'M', WorkTree: 'M' }), "Git row status");
                files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.FullPath == path);
                wait(() => code.IsVisible && code.ShowLineNumbers && diff.IsEffectivelyVisible && diff.Bounds.Width > 0, "source preview offers Diff");
                var name = Find<TextBlock>("PreviewName");
                var info = Find<TextBlock>("PreviewInfo");
                var header = Find<Grid>("PreviewHeader");
                var modes = Find<Grid>("GitPreviewModes");
                var entry = (Entry)files.SelectedItem!;
                check(header.Bounds.Height == 32 && modes.Bounds.Height == 26 && info.Text == entry.Size &&
                    ToolTip.GetTip(name)?.ToString() == $"{path}\nModified {entry.Modified}" &&
                    !Find<TextBlock>("InlinePreviewInfo").IsEffectivelyVisible, "compact header, diff tabs and file metadata");
                var wrap = Find<ToggleButton>("WrapToggle");
                bool wrapped = code.WordWrap;
                wrap.Focus(NavigationMethod.Tab);
                Key(PhysicalKey.Enter);
                check(code.WordWrap != wrapped && wrap.IsChecked == code.WordWrap && wrap.IsKeyboardFocusWithin,
                    "Wrap reports keyboard toggle state");
                Click(wrap);
                // A Git refresh that reloads the preview just as the button is pressed can drop the press; press it again once.
                var wrapPressed = System.Diagnostics.Stopwatch.StartNew();
                while (code.WordWrap != wrapped && wrapPressed.ElapsedMilliseconds < 1500)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(20);
                }
                if (code.WordWrap != wrapped) Click(wrap);
                check(code.WordWrap == wrapped, "pointer restores Wrap");
                Click(diff);
                // A Git refresh that reloads the preview just as the button is pressed can drop the press; press it again once.
                var pressed = System.Diagnostics.Stopwatch.StartNew();
                while (diff.IsChecked != true && pressed.ElapsedMilliseconds < 1500)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(20);
                }
                if (diff.IsChecked != true) Click(diff);
                try
                {
                    wait(() => code.IsVisible && code.Text.Contains("+    public string Name = \"working\";"), "pointer opens unstaged diff");
                }
                catch (TimeoutException ex)
                {
                    throw new InvalidOperationException($"Diff checked: {diff.IsChecked}, status: {Find<TextBlock>("PreviewStatus").Text}, "
                        + $"message: {Find<TextBlock>("PreviewText").Text}, file: {(files.SelectedItem as Entry)?.Git}, "
                        + $"Git status: {Find<Button>("GitSummary").Content} ({ToolTip.GetTip(Find<Button>("GitSummary"))}), document: {code.Text}", ex);
                }
                check(code.IsReadOnly && unstaged.IsChecked == true, "read-only unified diff");

                wait(() => staged.IsEffectivelyVisible && staged.Bounds.Width > 0, "staged switch arranged");
                check(staged.Focus(NavigationMethod.Tab), "staged switch accepts keyboard focus");
                Key(PhysicalKey.Enter);
                try
                {
                    wait(() => code.IsVisible && code.Text.Contains("+    public string Name = \"staged\";"), "keyboard opens staged diff");
                }
                catch (TimeoutException ex)
                {
                    throw new InvalidOperationException($"Focused: {window.FocusManager?.GetFocusedElement()}, staged: {staged.IsChecked}, "
                        + $"status: {Find<TextBlock>("PreviewStatus").Text}, preview: {Find<TextBlock>("PreviewText").Text}, "
                        + $"file: {(files.SelectedItem as Entry)?.Git}, patch: {code.Text}", ex);
                }
                check(staged.IsKeyboardFocusWithin && staged.IsChecked == true && !code.Text.Contains("working"), "stage mode and keyboard focus");
                if (capture != null) ViewChecks.Save(window, capture, "git-diff");
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => window.ActualThemeVariant == ThemeVariant.Light && code.IsVisible, "light diff preview");
                if (capture != null) ViewChecks.Save(window, capture, "git-diff-light");
                Find<MenuItem>("DarkTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                window.Width = 860;
                wait(() => code.IsVisible && Find<StackPanel>("DrawerNav").IsEffectivelyVisible, "compact diff drawer");
                check(unstaged.Bounds.Width > 0 &&
                      unstaged.TranslatePoint(new Point(unstaged.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width,
                    "compact diff switches fit");
                if (capture != null) ViewChecks.Save(window, capture, "git-diff-compact");
                var fileMode = Find<ToggleButton>("FilePreviewMode");
                fileMode.Focus();
                Key(PhysicalKey.Enter);
                wait(() => code.IsVisible && code.ShowLineNumbers && code.Text.StartsWith("class Example"), "return to source");

                window.Width = 1280;
                ViewChecks.SetPreview(window, false);
                files.Focus();
                Key(PhysicalKey.D, RawInputModifiers.Control);
                wait(() => code.IsVisible && diff.IsChecked == true, "Ctrl+D temporarily opens a main-pane diff");
                Key(PhysicalKey.Escape);
                wait(() => files.IsKeyboardFocusWithin && !code.IsVisible, "Escape closes the temporary main-pane diff");
                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var other = Find<ListBox>("OtherFiles");
                var otherAddress = Find<TextBox>("OtherAddress");
                wait(() => otherAddress.Text == repo, "right pane opened");
                otherAddress.Focus();
                otherAddress.Text = otherFolder;
                Key(PhysicalKey.Enter);
                wait(() => other.Items.OfType<Entry>().Any(entry => entry.Git is { WorkTree: '?' }), "right pane Git status");
                other.SelectedIndex = 0;
                var selection = files.SelectedItem;
                other.Focus();
                Key(PhysicalKey.D, RawInputModifiers.Control);
                wait(() => code.IsVisible && code.Text.Contains("+right pane diff"), "right pane diff shortcut");
                Key(PhysicalKey.Escape);
                wait(() => other.IsKeyboardFocusWithin && !code.IsVisible, "right pane regains focus after closing diff");
                check(ReferenceEquals(selection, files.SelectedItem), "right diff keeps primary selection");
                other.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == "Preview Git diff   Ctrl+D")
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => code.IsVisible && code.Text.Contains("+right pane diff"), "right pane diff context command");
            }
            finally { window.Close(); }
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                foreach (string file in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
            fixture.Delete(true);
        }

        void Git(params string[] args) => GitWorkspace.RunAsync(repo, args, default).GetAwaiter().GetResult();
    }
}
