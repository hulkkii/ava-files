using Tmds.Ssh;

namespace AvaFiles.Desktop;

// Keep remote paths literal, including spaces, # and %. Only the server resolves them.
internal readonly record struct Sftp(string Host, string Path)
{
    internal static bool IsRemote(string? address) => address?.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase) == true;

    internal static Sftp Parse(string address)
    {
        if (!IsRemote(address)) throw new ArgumentException("Expected an SFTP address.");
        int slash = address.IndexOf('/', 7);
        string host = slash < 0 ? address[7..] : address[7..slash];
        if (host.Length == 0 || host.StartsWith('-') || host.Any(c => char.IsWhiteSpace(c) || c is ':' or '\\') ||
            address.Any(char.IsControl)) throw new ArgumentException("Enter user@host or an SSH config alias without options or passwords.");
        return new(host, slash < 0 ? "" : address[slash..]);
    }

    internal string Name => Path is "" or "/" ? Host : Path[(Path.LastIndexOf('/') + 1)..];
    internal string Parent => Path is "" or "/" ? "" : $"sftp://{Host}{Path[..Math.Max(1, Path.LastIndexOf('/'))]}";
    internal string Child(string name) => Path.TrimEnd('/') + "/" + name;
    public override string ToString() => $"sftp://{Host}{Path}";
}

internal static class SftpFolders
{
    internal static Task UploadFolder(this SftpClient client, string path, string temp, CancellationToken token) =>
        Task.Run(async () => await client.UploadDirectoryEntriesAsync(path, temp, new UploadEntriesOptions
        {
            IncludeSubdirectories = true, Overwrite = false, TargetDirectoryCreation = TargetDirectoryCreation.None,
            FollowDirectoryLinks = false, FollowFileLinks = false,
            ShouldInclude = (ref LocalFileEntry entry) => !File.GetAttributes(entry.ToFullPath()).HasFlag(FileAttributes.ReparsePoint)
                ? true : throw new IOException($"Cannot copy link: {entry.ToFullPath()}")
        }, cancellationToken: token), token);

    internal static Task DownloadFolder(this SftpClient client, string path, string target, CancellationToken token) =>
        Task.Run(async () =>
        {
            var stage = FileActions.Stage(Path.GetDirectoryName(target)!);
            string payload = Path.Combine(stage.FullName, "folder");
            try
            {
                await client.DownloadDirectoryEntriesAsync(path, payload, new DownloadEntriesOptions
                {
                    IncludeSubdirectories = true, Overwrite = false, TargetDirectoryCreation = TargetDirectoryCreation.CreateNew,
                    FollowDirectoryLinks = false, FollowFileLinks = false,
                    FileTypeFilter = UnixFileTypeFilter.RegularFile | UnixFileTypeFilter.Directory | UnixFileTypeFilter.SymbolicLink,
                    ShouldInclude = (ref SftpFileEntry entry) =>
                    {
                        if (entry.FileType == UnixFileType.SymbolicLink) throw new IOException($"Cannot copy link: {entry.FileName}");
                        FileActions.Child(payload, entry.FileName.ToString());
                        return true;
                    }
                }, cancellationToken: token);
                token.ThrowIfCancellationRequested();
                Directory.Move(payload, target);
            }
            finally { FileActions.RemoveStage(stage); }
        }, token);
}

public partial class MainWindow
{
    readonly Dictionary<string, (SshClient Ssh, SftpClient Files)> connections = new();
    readonly Dictionary<string, SemaphoreSlim> connecting = new();
    readonly HashSet<string> failedHosts = new();
    internal SshConfigSettings SshConfig { get; } = new()
    {
        Options = { [SshConfigOption.StrictHostKeyChecking] = "yes", [SshConfigOption.ConnectTimeout] = "5" }
    };

    void Disconnect(string host, SshClient ssh)
    {
        if (!connections.TryGetValue(host, out var current) || current.Ssh != ssh) return;
        connections.Remove(host);
        current.Files.Dispose();
        ssh.Dispose();
        UpdateHostIndicators();
    }

    async Task<SftpClient> ConnectSftp(string host, CancellationToken token)
    {
        if (!connecting.TryGetValue(host, out var gate)) connecting[host] = gate = new(1, 1);
        await gate.WaitAsync(token);
        try
        {
            if (connections.TryGetValue(host, out var existing))
            {
                if (!existing.Ssh.Disconnected.IsCancellationRequested) return existing.Files;
                Disconnect(host, existing.Ssh);
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var ssh = new SshClient(host, SshConfig);
            try
            {
                var files = await ssh.OpenSftpClientAsync(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                connections.Add(host, (ssh, files));
                ssh.Disconnected.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Disconnect(host, ssh)));
                failedHosts.Remove(host);
                UpdateHostIndicators();
                return files;
            }
            catch (Exception ex)
            {
                ssh.Dispose();
                token.ThrowIfCancellationRequested();
                failedHosts.Add(host);
                UpdateHostIndicators();
                if (timeout.IsCancellationRequested || ex is TimeoutException)
                    throw new TimeoutException("Connection timed out after 5 seconds.", ex);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    async Task<(string Address, List<Entry> Entries)> ReadSftp(string address, bool hidden, CancellationToken token)
    {
        var remote = Sftp.Parse(address);
        var client = await ConnectSftp(remote.Host, token);
        string path = remote.Path.Length == 0 ? client.WorkingDirectory.Path : await client.GetRealPathAsync(remote.Path, token);
        remote = new(remote.Host, path);
        var options = new Tmds.Ssh.EnumerationOptions
        {
            RecurseSubdirectories = false, FollowDirectoryLinks = false, FollowFileLinks = false,
            FileTypeFilter = UnixFileTypeFilter.Directory | UnixFileTypeFilter.RegularFile
        };
        var entries = new List<Entry>();
        var listing = client.GetDirectoryEntriesAsync(path, (ref SftpFileEntry entry) =>
        {
            string name = entry.FileName.ToString();
            if (name is "" or "." or ".." || name.Contains('/') || name.Any(char.IsControl) || (!hidden && name.StartsWith('.'))) return null;
            return new Entry($"sftp://{remote.Host}{remote.Child(name)}", entry.FileType == UnixFileType.Directory,
                entry.Length, entry.LastWriteTime.LocalDateTime);
        }, options);
        await foreach (var item in listing.WithCancellation(token).ConfigureAwait(false))
            if (item != null) entries.Add(item);
        return (remote.ToString(), entries);
    }

    async Task<byte[]> RemotePrefix(Entry entry, int limit, CancellationToken token)
    {
        var remote = Sftp.Parse(entry.FullPath);
        var client = await ConnectSftp(remote.Host, token);
        await using var stream = await client.OpenFileAsync(remote.Path, FileAccess.Read, cancellationToken: token)
            ?? throw new IOException("Remote file no longer exists.");
        byte[] bytes = new byte[(int)Math.Min(entry.Bytes, limit)];
        await stream.ReadExactlyAsync(bytes, token);
        return bytes;
    }
}
