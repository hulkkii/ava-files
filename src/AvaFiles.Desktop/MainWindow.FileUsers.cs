using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

/// <summary>Shows which processes hold the selected files open, from the menus, Ctrl+P, or after an "in use" failure.</summary>
public partial class MainWindow
{
    internal static Func<IFileLockFinder?> DefaultFileLockFinder { get; set; } = FileLocks.Create;

    IFileLockFinder? fileLocks;
    internal Window? FileUsersDialog { get; private set; }

    /// <summary>The files on disk behind the selected entries. A ZIP member is held through its archive.</summary>
    static string[] DiskPaths(IEnumerable<Entry> entries) => entries.Select(entry => DiskPath(entry.FullPath)).Distinct(PathComparer).ToArray();

    static StringComparer PathComparer => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The file on disk behind an address: a ZIP address maps to its archive.</summary>
    static string DiskPath(string address)
    {
        if (!ArchiveLocation.IsArchiveLocation(address)) return address;
        try { return ArchiveLocation.Parse(address).ArchivePath; }
        catch (ArgumentException) { return address; }
    }

    MenuItem[] FileUsersMenu(bool other) => fileLocks == null ? [] : [Menu("Who is using this?", () => ShowSelectedFileUsers(other))];

    void ShowSelectedFileUsers(bool other) => ShowEntryFileUsers(other ? OtherSelection : Selected);

    void ShowEntryFileUsers(Entry[] entries)
    {
        if (entries.Length == 0) { Status.Text = "Select a file or folder first."; return; }
        ShowFileUsers(DiskPaths(entries), null);
    }

    /// <summary>After a failure, names the processes that hold the file when the failure says it is in use.</summary>
    internal bool OfferFileUsers(Exception failure, IEnumerable<string> fallback)
    {
        if (fileLocks == null || !FileLocks.IsInUse(failure)) return false;
        string[] candidates = fallback.ToArray();
        string? named = FileLocks.PathIn(failure);
        if (named == null && candidates.Length == 0) return false;
        ShowFileUsers(candidates, failure.Message, named);
        return true;
    }

    /// <param name="named">A path the failure names. It is checked instead of <paramref name="paths"/> when it exists; that test
    /// touches the disk, so it runs with the lookup off the UI thread.</param>
    void ShowFileUsers(string[] paths, string? failure, string? named = null)
    {
        if (fileLocks is not { } finder) { Status.Text = "Finding the programs that use a file isn't available on this system."; return; }
        FileUsersDialog?.Close();
        string[] shown = named != null ? [named] : paths;
        string subject = shown.Length == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(shown[0])) : $"{shown.Length:N0} items";
        var dialog = FileUsersDialog = new Window
        {
            Title = $"Who is using {subject}?", Width = 520, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var body = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        if (failure != null) body.Children.Add(new TextBlock { Text = failure, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var summary = new TextBlock { Name = "FileUsersSummary", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } };
        var list = new StackPanel { Name = "FileUsersList", Spacing = 6 };
        body.Children.Add(summary);
        body.Children.Add(list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var refresh = new Button { Content = "Refresh" };
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => dialog.Close();
        buttons.Children.Add(refresh);
        buttons.Children.Add(close);
        body.Children.Add(buttons);
        dialog.Content = body;

        CancellationTokenSource? request = null;
        async void Load()
        {
            request?.Cancel();
            var current = request = new CancellationTokenSource();
            summary.Text = "Checking…";
            list.Children.Clear();
            refresh.IsEnabled = false;
            try
            {
                var (lockers, truncated) = await Task.Run(() =>
                {
                    string[] targets = named != null && (File.Exists(named) || Directory.Exists(named)) || paths.Length == 0 ? [named!] : paths;
                    var (files, cut) = FileLocks.Expand(targets, current.Token);
                    return (finder.Find(files, current.Token), cut);
                }, current.Token);
                if (current.IsCancellationRequested) return;
                summary.Text = (lockers.Count == 0 ? "No program has it open right now." : lockers.Count == 1 ? "1 program has it open." : $"{lockers.Count} programs have it open.")
                    + (truncated ? $" Checked the first {FileLocks.FolderFileLimit:N0} files." : "");
                foreach (var locker in lockers) list.Children.Add(FileUserRow(finder, locker));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!current.IsCancellationRequested) summary.Text = ex.Message; }
            finally { if (request == current) refresh.IsEnabled = true; }
        }
        refresh.Click += (_, _) => Load();
        dialog.Closed += (_, _) => { request?.Cancel(); if (FileUsersDialog == dialog) FileUsersDialog = null; };
        dialog.Opened += (_, _) => close.Focus();
        Load();
        _ = dialog.ShowDialog(this);
    }

    Control FileUserRow(IFileLockFinder finder, FileLocker locker)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = $"{locker.Name}   PID {locker.ProcessId}", TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        if (locker.WindowTitle is { } title && title != locker.Name)
            text.Children.Add(new TextBlock { Text = title, Classes = { "muted" }, FontSize = 12, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        if (finder.CanShowWindows)
        {
            var show = new Button { Content = "Show window", IsEnabled = locker.Window != 0 };
            AutomationProperties.SetName(show, $"Show the window of {locker.Name}");
            ToolTip.SetTip(show, locker.Window != 0 ? "Bring its window to the front" : "This program has no window to show");
            ToolTip.SetShowOnDisabled(show, true);
            show.Click += (_, _) => { if (!finder.ShowWindow(locker)) Status.Text = $"Could not show the window of {locker.Name}."; };
            Grid.SetColumn(show, 1);
            row.Children.Add(show);
        }
        return row;
    }
}
