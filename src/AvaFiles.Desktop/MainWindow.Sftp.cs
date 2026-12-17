using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    string RecentFile => Path.Combine(Path.GetDirectoryName(settings)!, "sftp-hosts.txt");
    string[]? recentHosts;

    void SftpClick(object? sender, RoutedEventArgs e) => ShowSftp(otherPaneActive);

    async void ShowSftp(bool other)
    {
        var dialog = new SftpWindow();
        dialog.Right.IsChecked = other;
        if (await dialog.ShowDialog<string?>(this) is { } path)
            OpenPlace(path, dialog.Right.IsChecked == true);
    }

    async void OpenPlace(string path, bool other)
    {
        if (other)
        {
            if (!OtherPane.IsVisible) SetSplitPane(true);
            await BrowseOther(path);
            if (OtherReady) OtherFiles.Focus();
        }
        else
        {
            await Browse(path);
            Files.Focus();
        }
    }

    string TypedAddress(string path)
    {
        path = path.Trim();
        if (path.StartsWith("ssh ", StringComparison.Ordinal)) return "sftp://" + path[4..].Trim();
        return Sftp.IsRemote(path) ? path : TypedPath.Expand(path, home, SystemFolders.Downloads);
    }

    static string RemoteLabel(string path)
    {
        var remote = Sftp.Parse(path);
        return remote.Name == remote.Host ? remote.Host : $"{remote.Name} · {remote.Host}";
    }

    void RememberHost(string host)
    {
        if (recentHosts?.FirstOrDefault() == host) return;
        recentHosts = (recentHosts ?? []).Prepend(host).Distinct().Take(8).ToArray();
        SaveRecentHosts();
    }

    void SaveRecentHosts()
    {
        BuildRecentHosts();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllLines(RecentFile, recentHosts!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void BuildRecentHosts()
    {
        if (recentHosts == null)
        {
            try { recentHosts = File.Exists(RecentFile) ? File.ReadLines(RecentFile).Take(8).ToArray() : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { recentHosts = []; }
        }
        RecentHosts.Children.Clear();
        foreach (string host in recentHosts)
        {
            string path = "sftp://" + host;
            if (pins.Contains(path)) continue;
            if (RecentHosts.Children.Count == 0)
                RecentHosts.Children.Add(new TextBlock { Text = "Recent SSH", Classes = { "muted" }, Margin = new Thickness(12, 6, 0, 2) });
            var button = AddPlace(RecentHosts, host, path, "IconTerminal");
            button.ContextMenu = new ContextMenu { ItemsSource = new[]
            {
                Menu("Open in right pane", () => OpenPlace(path, true)),
                Menu("Pin to sidebar", () => _ = SetPinned(path, true)),
                Menu("Forget host", () => { recentHosts = recentHosts.Where(h => h != host).ToArray(); SaveRecentHosts(); })
            }};
        }
    }

    void ShowRemotePreview(Entry entry)
    {
        detachedGitPreview = null;
        explicitPreviewPath = entry.FullPath;
        UpdateInspector();
        ExpandPreview.Focus();
    }

    static readonly DataFormat<string> RemoteFormat = DataFormat.CreateStringApplicationFormat("avafiles-sftp");
    static (string Id, string[] Paths)? remoteClipboard, remoteDrag;

    static DataTransfer RemoteTransfer(Entry[] entries, bool drag)
    {
        var selection = (Guid.NewGuid().ToString("N"), entries.Select(e => e.FullPath).ToArray());
        if (drag) remoteDrag = selection; else remoteClipboard = selection;
        var item = new DataTransferItem();
        item.Set(RemoteFormat, selection.Item1);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    async Task CopySftp(string[] paths, string destination, bool move)
    {
        if (busy) { Status.Text = "A file operation is already running."; return; }
        if (move) { Status.Text = "Use Copy for SFTP. Moving is unavailable."; return; }
        bool upload = Sftp.IsRemote(destination);
        if (paths.Length == 0 || paths.Any(path => Sftp.IsRemote(path) == upload || ArchiveLocation.IsArchiveLocation(path)) ||
            ArchiveLocation.IsArchiveLocation(destination))
        { Status.Text = "Select files to copy between a local folder and an SSH host."; return; }

        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        transferCancel = cancel;
        TransferPanel.IsVisible = TransferBar.IsIndeterminate = true;
        var task = ChangeFiles("Starting SFTP copy…", async () =>
        {
            foreach (string path in paths.Distinct())
            {
                token.ThrowIfCancellationRequested();
                var remote = Sftp.Parse(upload ? destination : path);
                var client = await ConnectSftp(remote.Host, token);
                string name = upload ? Path.GetFileName(path) : remote.Name;
                Status.Text = (upload ? "Uploading " : "Downloading ") + name + "…";
                if (upload)
                {
                    if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                        throw new IOException("SFTP supports copying regular files only.");
                    string target = remote.Child(name);
                    if (await client.GetAttributesAsync(target, followLinks: false, filter: null, cancellationToken: token) != null)
                        throw new IOException($"{name} already exists on the host.");
                    string temp = remote.Child($".ava-{Guid.NewGuid():N}");
                    try
                    {
                        await client.UploadFileAsync(path, temp, overwrite: false, cancellationToken: token);
                        await client.RenameAsync(temp, target, token);
                    }
                    catch
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        try { await client.DeleteFileAsync(temp, cleanup.Token); } catch { }
                        throw;
                    }
                }
                else
                {
                    var attrs = await client.GetAttributesAsync(remote.Path, followLinks: false, filter: null, cancellationToken: token);
                    if (attrs?.FileType != Tmds.Ssh.UnixFileType.RegularFile)
                        throw new IOException("SFTP supports copying regular files only.");
                    string target = FileActions.Child(destination, name);
                    if (FileActions.TargetExists(target)) throw new IOException($"{name} already exists locally.");
                    string temp = Path.Combine(destination, $".ava-{Guid.NewGuid():N}");
                    var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                    try
                    {
                        await using (output)
                        {
                            await client.DownloadFileAsync(remote.Path, output, cancellationToken: token);
                            if (output.Length != attrs.Length) throw new IOException($"{name} changed. Refresh and retry.");
                        }
                        token.ThrowIfCancellationRequested();
                        File.Move(temp, target);
                    }
                    finally { File.Delete(temp); }
                }
            }
        }, []);
        transferTask = task;
        try
        {
            if (await task) Status.Text = paths.Length == 1 ? "Copied 1 file." : $"Copied {paths.Length} files.";
            else if (token.IsCancellationRequested) Status.Text = "SFTP copy canceled.";
        }
        finally { transferCancel = null; TransferPanel.IsVisible = false; }
    }
}
