using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    string FollowFile => Path.Combine(Path.GetDirectoryName(settings)!, "expand-current");
    readonly HashSet<string> expandedFolders = [];
    static readonly Geometry ClosedArrow = Geometry.Parse("M2,1 L5,4 L2,7");
    static readonly Geometry OpenArrow = Geometry.Parse("M1,2 L4,5 L7,2");

    void FollowChanged(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            if (FollowFolder.IsChecked) File.WriteAllText(FollowFile, "1");
            else File.Delete(FollowFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        if (FollowFolder.IsChecked) BuildSidebar();
    }

    bool FollowPath(string path)
    {
        if (!FollowFolder.IsChecked) return false;
        string current = ActiveFolder();
        if (Sftp.IsRemote(path))
            return Sftp.IsRemote(current) && current.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal)
                && connections.ContainsKey(Sftp.Parse(path).Host);
        if (Sftp.IsRemote(current) || ArchiveLocation.IsArchiveLocation(current)) return false;
        string prefix = Path.TrimEndingDirectorySeparator(path);
        if (!Path.EndsInDirectorySeparator(prefix)) prefix += Path.DirectorySeparatorChar;
        return current.Length > prefix.Length && current.StartsWith(prefix,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    void AddBranch(StackPanel panel, Button row, Grid content, string path, Button? parent)
    {
        var glyph = new Avalonia.Controls.Shapes.Path { Data = ClosedArrow, Width = 8, Height = 8,
            StrokeThickness = 1.4, Classes = { "crumb-chevron" } };
        var arrow = new Button
        {
            Content = glyph, Classes = { "quiet" }, Width = 18, MinWidth = 0, MinHeight = 22,
            Padding = default, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-7, 0, 0, 0), Focusable = false
        };
        foreach (var icon in content.Children.Where(c => Grid.GetColumn(c) == 0)) icon.Margin = new Thickness(12, 0, 0, 0);
        content.Children.Add(arrow);
        var branch = new StackPanel { IsVisible = false, Margin = new Thickness(12, 0, 0, 0) };
        panel.Children.Add(branch);
        CancellationTokenSource? loading = null;
        bool remote = Sftp.IsRemote(path);
        void State(bool open)
        {
            branch.IsVisible = open;
            glyph.Data = open ? OpenArrow : ClosedArrow;
            string label = open ? "Collapse" : "Expand";
            AutomationProperties.SetName(arrow, $"{label} {path}");
            ToolTip.SetTip(arrow, label);
        }
        void Collapse()
        {
            expandedFolders.Remove(path);
            loading?.Cancel();
            State(false);
            branch.Children.Clear();
        }
        async void Expand()
        {
            if (branch.IsVisible) return;
            if (remote && !connections.ContainsKey(Sftp.Parse(path).Host))
            {
                Status.Text = "Open the SSH host before expanding its folders.";
                return;
            }
            State(true);
            expandedFolders.Add(path);
            var hint = new TextBlock { Text = "Loading…", Classes = { "muted" }, Margin = new Thickness(12, 4), TextTrimming = TextTrimming.CharacterEllipsis };
            branch.Children.Add(hint);
            using var request = new CancellationTokenSource();
            loading = request;
            try
            {
                var folders = await ChildFolders(path, request.Token);
                if (request.IsCancellationRequested) return;
                if (folders.Length == 0) { hint.Text = "No subfolders"; return; }
                branch.Children.Clear();
                // Keep the active branch reachable even in a very large directory.
                if (folders.Length > 60 && FollowFolder.IsChecked)
                {
                    int index = Array.FindIndex(folders, p => p == ActiveFolder() || FollowPath(p));
                    if (index >= 60) (folders[0], folders[index]) = (folders[index], folders[0]);
                }
                int shown = 0;
                void ShowPage()
                {
                    int end = Math.Min(shown + 60, folders.Length);
                    while (shown < end)
                    {
                        string child = folders[shown++];
                        string name = remote ? Sftp.Parse(child).Name : Path.GetFileName(child);
                        var button = AddPlace(branch, name, child, "IconFolder", parent: row);
                        button.ContextMenu = PathMenu(child, false);
                    }
                    if (shown == folders.Length) return;
                    var more = new Button { Content = "Show more…", Classes = { "quiet", "place" } };
                    more.Click += (_, _) =>
                    {
                        int next = branch.Children.IndexOf(more);
                        branch.Children.Remove(more);
                        ShowPage();
                        branch.Children[next].Focus();
                    };
                    branch.Children.Add(more);
                }
                ShowPage();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { hint.Text = "Cannot open folder"; ToolTip.SetTip(hint, ex.Message); Status.Text = ex.Message; }
            finally { if (loading == request) loading = null; }
        }
        State(false);
        row.DetachedFromVisualTree += (_, _) => loading?.Cancel();
        arrow.Click += (_, e) =>
        {
            e.Handled = true;
            row.Focus();
            if (branch.IsVisible) Collapse(); else Expand();
        };
        row.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Right)
            {
                if (branch.IsVisible) branch.Children.OfType<Button>().FirstOrDefault()?.Focus();
                else Expand();
            }
            else if (e.Key == Key.Left)
            {
                if (branch.IsVisible) Collapse();
                else parent?.Focus();
            }
            else return;
            e.Handled = true;
        };
        if ((!remote || connections.ContainsKey(Sftp.Parse(path).Host)) && (expandedFolders.Contains(path) || FollowPath(path)))
            Dispatcher.UIThread.Post(() => { if (row.IsAttachedToVisualTree()) Expand(); }, DispatcherPriority.Loaded);
        if (FollowFolder.IsChecked && path == ActiveFolder())
            Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
    }
}
