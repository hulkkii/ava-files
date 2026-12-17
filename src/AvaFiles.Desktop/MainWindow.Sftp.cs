using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;
using Tmds.Ssh;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    string RecentFile => Path.Combine(Path.GetDirectoryName(settings)!, "sftp-hosts.txt");
    string[]? recentHosts;

    string retryPath = "";
    bool retryOther;

    void ShowSftpError(string path, bool other, Exception error)
    {
        retryPath = path;
        retryOther = other;
        string host = path[7..].Split('/')[0];
        string reason = error is TimeoutException ? error.Message : error.GetBaseException() switch
        {
            SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "Connection refused. Check the SSH service and port.",
            SocketException { SocketErrorCode: SocketError.HostNotFound } => "Host not found. Check the address or Tailscale.",
            SocketException { SocketErrorCode: SocketError.NetworkUnreachable or SocketError.HostUnreachable } => "Host unreachable. Check the network or Tailscale.",
            _ => error.Message
        };
        SftpMessage.Text = $"SSH · {host} · {reason}";
        ToolTip.SetTip(SftpMessage, $"{path}\n{error.Message}");
        SftpError.IsVisible = true;
    }

    void ClearSftpError(bool other)
    {
        if (other == retryOther) SftpError.IsVisible = false;
    }

    void RetrySftp(object? sender, RoutedEventArgs e) => OpenPlace(retryPath, retryOther);

    void DismissSftpError(object? sender, RoutedEventArgs e)
    {
        SftpError.IsVisible = false;
        (retryOther ? OtherFiles : Files).Focus();
    }

    List<SftpWindow.Peer> peers = [];
    readonly CancellationTokenSource peerLifetime = new();
    readonly DispatcherTimer peerTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    bool readingPeers;

    void InitializeHostStatus()
    {
        peerTimer.Tick += (_, _) => RefreshPeers();
        Activated += (_, _) => { peerTimer.Start(); RefreshPeers(); };
        Deactivated += (_, _) => peerTimer.Stop();
        Closed += (_, _) => { peerTimer.Stop(); peerLifetime.Cancel(); };
    }

    async void RefreshPeers()
    {
        if (readingPeers || !(pins.Any(Sftp.IsRemote) || recentHosts?.Length > 0)) return;
        readingPeers = true;
        try { peers = await SftpWindow.ReadPeers(peerLifetime.Token); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or System.ComponentModel.Win32Exception
            or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {
            peers = []; // The CLI is optional. Unknown is different from offline.
        }
        finally { readingPeers = false; }
        if (!peerLifetime.IsCancellationRequested) UpdateHostIndicators();
    }

    void AddHostIndicator(Button button, Grid content, string path)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(5, 0), IsHitTestVisible = false };
        content.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(dot, 3);
        content.Children.Add(dot);
        button.Tag = (path, dot);
        UpdateHostIndicator(button, path, dot);
    }

    void UpdateHostIndicators()
    {
        foreach (var button in Pins.Children.Concat(RecentHosts.Children).OfType<Button>())
            if (button.Tag is (string path, Ellipse dot)) UpdateHostIndicator(button, path, dot);
    }

    void UpdateHostIndicator(Button button, string path, Ellipse dot)
    {
        string host = path[7..].Split('/')[0];
        string address = host[(host.LastIndexOf('@') + 1)..].TrimEnd('.');
        var peer = peers.Find(p => p.IP == address || p.Dns.Equals(address, StringComparison.OrdinalIgnoreCase)
            || p.Name.Equals(address, StringComparison.OrdinalIgnoreCase));
        var (state, color) = connections.ContainsKey(host) ? ("SSH connected", "RiverConnected")
            : failedHosts.Contains(host) ? ("SSH connection failed", "RiverDanger")
            : ("SSH disconnected", "RiverMuted");
        if (peer != null) state += peer.Online ? " · Tailscale online" : " · Tailscale offline";
        dot[!Ellipse.FillProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(color);
        AutomationProperties.SetHelpText(button, state);
        ToolTip.SetTip(button, $"{path}\n{state}");
    }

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
                Menu("Forget host", () =>
                {
                    recentHosts = recentHosts.Where(h => h != host).ToArray();
                    SaveRecentHosts();
                    if (recentFolders.RemoveAll(p => p == path || p.StartsWith(path + "/", StringComparison.Ordinal)) > 0)
                        SaveAddresses();
                })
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
        { Status.Text = "Select files or folders to copy between a local folder and an SSH host."; return; }

        paths = upload ? FileActions.TopLevel(paths) : paths.Distinct().ToArray();
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        transferCancel = cancel;
        TransferPanel.IsVisible = TransferBar.IsIndeterminate = true;
        var clock = new System.Diagnostics.Stopwatch();
        var progress = new TransferProgress(token);
        int index = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            if (clock.IsRunning && !token.IsCancellationRequested)
                ShowTransferProgress(progress, false, index, paths.Length, clock.Elapsed);
        };
        timer.Start();
        var task = ChangeFiles("Starting SFTP copy…", async () =>
        {
            for (index = 0; index < paths.Length; index++)
            {
                string path = paths[index];
                token.ThrowIfCancellationRequested();
                var remote = Sftp.Parse(upload ? destination : path);
                var client = await ConnectSftp(remote.Host, token);
                string name = upload ? Path.GetFileName(path) : remote.Name;
                progress = new TransferProgress(token) { Current = name };
                var handler = new SftpProgress(progress);
                TransferBar.IsIndeterminate = true;
                clock.Restart();
                Status.Text = (upload ? "Uploading " : "Downloading ") + name + "…";
                if (upload)
                {
                    var attributes = File.GetAttributes(path);
                    if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("SFTP cannot copy links.");
                    if (name.Length == 0 || name.Any(char.IsControl)) throw new IOException("Select a named file or folder.");
                    string target = remote.Child(name);
                    if (await client.GetAttributesAsync(target, followLinks: false, filter: null, cancellationToken: token) != null)
                        throw new IOException($"{name} already exists on the host.");
                    string temp = remote.Child($".ava-{Guid.NewGuid():N}");
                    bool directory = attributes.HasFlag(FileAttributes.Directory);
                    if (directory) await client.CreateNewDirectoryAsync(temp, token);
                    try
                    {
                        if (directory)
                            await client.UploadFolder(path, temp, handler, token);
                        else await client.UploadFileAsync(path, temp, overwrite: false, progress: handler, cancellationToken: token);
                        token.ThrowIfCancellationRequested();
                        if (await client.GetAttributesAsync(target, followLinks: false, filter: null, cancellationToken: token) != null)
                            throw new IOException($"{name} already exists on the host.");
                        await client.RenameAsync(temp, target, token);
                    }
                    catch
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        try
                        {
                            if (directory)
                                await client.DeleteDirectoryAsync(temp, recursive: true, cancellationToken: cleanup.Token);
                            else await client.DeleteFileAsync(temp, cleanup.Token);
                        }
                        catch { }
                        throw;
                    }
                }
                else
                {
                    var attrs = await client.GetAttributesAsync(remote.Path, followLinks: false, filter: null, cancellationToken: token);
                    if (attrs?.FileType is not (UnixFileType.RegularFile or UnixFileType.Directory))
                        throw new IOException("Select a regular file or folder. SFTP cannot copy links.");
                    string target = FileActions.Child(destination, name);
                    if (FileActions.TargetExists(target)) throw new IOException($"{name} already exists locally.");
                    if (attrs.FileType == UnixFileType.Directory)
                    {
                        await client.DownloadFolder(remote.Path, target, handler, token);
                        clock.Stop();
                        continue;
                    }
                    string temp = Path.Combine(destination, $".ava-{Guid.NewGuid():N}");
                    var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                    try
                    {
                        await using (output)
                        {
                            await client.DownloadFileAsync(remote.Path, output, progress: handler, cancellationToken: token);
                            if (output.Length != attrs.Length) throw new IOException($"{name} changed. Refresh and retry.");
                        }
                        token.ThrowIfCancellationRequested();
                        File.Move(temp, target);
                    }
                    finally { File.Delete(temp); }
                }
                clock.Stop();
            }
        }, []);
        transferTask = task;
        try
        {
            if (await task) Status.Text = paths.Length == 1 ? "Copied 1 item." : $"Copied {paths.Length} items.";
            else if (token.IsCancellationRequested) Status.Text = "SFTP copy canceled.";
        }
        finally { timer.Stop(); transferCancel = null; TransferPanel.IsVisible = false; }
    }
}
