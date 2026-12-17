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

public partial class MainWindow
{
    readonly Dictionary<string, SftpClient> connections = new();
    readonly SemaphoreSlim connecting = new(1, 1);

    async Task<SftpClient> ConnectSftp(string host, CancellationToken token)
    {
        await connecting.WaitAsync(token);
        try
        {
            if (connections.TryGetValue(host, out var existing)) return existing;
            var client = new SftpClient(host, new SshConfigSettings
            {
                AutoReconnect = true,
                Options = { [SshConfigOption.StrictHostKeyChecking] = "yes" }
            });
            try
            {
                await client.ConnectAsync(token);
                token.ThrowIfCancellationRequested();
                connections.Add(host, client);
                return client;
            }
            catch { client.Dispose(); throw; }
        }
        finally { connecting.Release(); }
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
