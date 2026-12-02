using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

static class GitStatusChecks
{
    internal static void Run(MainWindow window, string deleted, Action<Func<bool>,string?> wait,
        Action<bool,string> check, string? capture)
    {
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var summary = Find<Button>("GitSummary");
        var files = Find<ListBox>("Files");
        wait(() => summary.Content?.ToString()?.EndsWith("5 changed") == true && summary.Bounds.Width > 0,
            "repo-wide change count includes deletions and hidden files");
        check(files.Items.OfType<Entry>().Any(file => file.GitMarker == "??"), "untracked marker in file list");
        var point = summary.TranslatePoint(new Point(summary.Bounds.Width/2, summary.Bounds.Height/2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        var changes = Find<ListBox>("GitChangesList");
        wait(() => summary.Flyout!.IsOpen && changes.ItemCount == 5, "status opens worktree change list");
        changes.SelectedItem = changes.Items.Single(item => item!.ToString()!.Contains(Path.GetFileName(deleted)));
        changes.Focus();
        TopLevel.GetTopLevel(changes)!.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var code = Find<AvaloniaEdit.TextEditor>("CodeView");
        wait(() => !summary.Flyout!.IsOpen && code.IsVisible && code.Text.Contains("-unique worktree phrase"),
            "deleted path opens its diff from the changes list");
        if (capture != null) ViewChecks.Save(window, capture, "git-status-deleted");
        var preview = Find<ToggleButton>("InspectorToggle");
        preview.IsChecked = false;
        preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        files.Focus();
    }
}
