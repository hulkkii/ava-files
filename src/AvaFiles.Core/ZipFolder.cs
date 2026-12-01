using System.IO.Compression;

namespace AvaFiles.Core;

public sealed record ArchiveItem(ArchiveLocation Location, bool IsDirectory, long Bytes, DateTime WriteTime,
    long CompressedBytes = 0);

public sealed class ZipFolder : IDisposable
{
    private const int MaxMetadataBytes = 8 * 1024 * 1024;
    private const int MaxItems = 50_000;
    private const int MaxPathLength = 4096;
    private const int MaxDepth = 64;
    internal const int MaxSearchBytes = 256 * 1024 * 1024;

    private readonly ZipArchive archive;
    private readonly ArchiveReadStream stream;
    private readonly Dictionary<string, Node> nodes = new(StringComparer.Ordinal);

    public ZipFolder(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(path);
        if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
            file.Length < 22)
            throw new InvalidDataException("This file is not a readable ZIP archive.");

        stream = new ArchiveReadStream(file.Open(FileMode.Open, FileAccess.Read, FileShare.Read), token);
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read);
            Index(path, token);
            stream.LimitReads(MaxSearchBytes, "ZIP compressed data exceeds the read limit.");
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private void Index(string path, CancellationToken token)
    {
        if (archive.Entries.Count > MaxItems)
            throw new InvalidDataException("ZIP exceeds the 50,000 item limit.");

        nodes.Add("", new Node(new ArchiveItem(new ArchiveLocation(path, ""), true, -1, default), false, null));
        int indexedCharacters = 0;
        foreach (var member in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = member.FullName;
            bool directory = name.EndsWith('/');
            if (directory) name = name[..^1];
            var attributes = (FileAttributes)(member.ExternalAttributes & 0xFFFF);
            int unixType = (member.ExternalAttributes >> 16) & 0xF000;
            if (name.Length == 0 || name.Length > MaxPathLength || name.IndexOfAny(['\\', ':']) >= 0 ||
                name.Any(char.IsControl) || (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                unixType is not (0 or 0x4000 or 0x8000) || member.Length < 0 || member.CompressedLength < 0)
                continue;

            var parts = name.Split('/');
            if (parts.Length > MaxDepth || parts.Any(part => part is "" or "." or ".."))
                continue;

            var parent = nodes[""];
            int length = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                length += parts[i].Length + (i == 0 ? 0 : 1);
                bool last = i == parts.Length - 1;
                bool folder = directory || !last;
                string memberPath = name[..length];
                bool hidden = parts[i].StartsWith('.') || (last && attributes.HasFlag(FileAttributes.Hidden));
                if (!nodes.TryGetValue(memberPath, out var node))
                {
                    indexedCharacters += length;
                    if (nodes.Count > MaxItems || indexedCharacters > MaxMetadataBytes)
                        throw new InvalidDataException("ZIP exceeds the folder index limit.");
                    node = new Node(new ArchiveItem(new ArchiveLocation(path, memberPath), folder,
                        folder ? -1 : member.Length, last ? member.LastWriteTime.LocalDateTime : default,
                        folder ? 0 : member.CompressedLength),
                        hidden, folder ? null : member);
                    nodes.Add(memberPath, node);
                    parent.Children!.Add(node);
                }
                else if (folder && (!node.Item.IsDirectory || last))
                {
                    node.Item = node.Item with { IsDirectory = true, Bytes = -1, CompressedBytes = 0,
                        WriteTime = last ? member.LastWriteTime.LocalDateTime : default };
                    node.Hidden = hidden;
                    node.Entry = null;
                    node.Children ??= [];
                }
                parent = node;
            }
        }
    }

    public IEnumerable<ArchiveItem> List(string memberPath, bool includeHidden, CancellationToken token) =>
        Enumerate(GetChildren(memberPath), includeHidden, recursive: false, token);

    internal IEnumerable<ArchiveItem> Descendants(string memberPath, bool includeHidden, CancellationToken token) =>
        Enumerate(GetChildren(memberPath), includeHidden, recursive: true, token);

    private List<Node> GetChildren(string memberPath) =>
        nodes.TryGetValue(memberPath, out var node) && node.Children is { } children
            ? children : throw new DirectoryNotFoundException("The ZIP folder could not be found.");

    private static IEnumerable<ArchiveItem> Enumerate(List<Node> children, bool includeHidden, bool recursive, CancellationToken token)
    {
        foreach (var child in children)
        {
            token.ThrowIfCancellationRequested();
            if (!includeHidden && child.Hidden) continue;
            yield return child.Item;
            if (recursive && child.Children is { } nested)
                foreach (var item in Enumerate(nested, includeHidden, recursive, token))
                    yield return item;
        }
    }

    internal Stream OpenArchiveMember(string memberPath) =>
        nodes.TryGetValue(memberPath, out var node) && node.Entry is { } entry
            ? entry.Open() : throw new FileNotFoundException("The ZIP member could not be found.");

    public (byte[] Bytes, bool Truncated) ReadArchivePrefix(string memberPath, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        this.stream.LimitReads(Math.Max(2 * 1024 * 1024, 2L * limit), "ZIP preview exceeds the compressed read limit.");
        using var stream = OpenArchiveMember(memberPath);
        long length = nodes[memberPath].Item.Bytes;
        var bytes = new byte[(int)Math.Min(length, limit)];
        for (int offset = 0; offset < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            int count = stream.Read(bytes.AsSpan(offset, Math.Min(4096, bytes.Length - offset)));
            if (count == 0) throw new InvalidDataException("The ZIP member ended before its declared length.");
            offset += count;
        }
        token.ThrowIfCancellationRequested();
        if (length <= limit && stream.ReadByte() != -1)
            throw new InvalidDataException("The ZIP member exceeds its declared length.");
        return (bytes, length > limit);
    }

    public void Dispose() => archive.Dispose();

    private sealed class Node(ArchiveItem item, bool hidden, ZipArchiveEntry? entry)
    {
        public ArchiveItem Item = item;
        public bool Hidden = hidden;
        public ZipArchiveEntry? Entry = entry;
        public List<Node>? Children = item.IsDirectory ? [] : null;
    }

    // ZipArchive reads the central directory eagerly. Limit its reads before it allocates the entry list.
    private sealed class ArchiveReadStream(FileStream file, CancellationToken token) : Stream
    {
        private long remaining = MaxMetadataBytes;
        private string limitMessage = "ZIP metadata exceeds the 8 MiB read limit.";
        public void LimitReads(long bytes, string message)
        {
            remaining = bytes;
            limitMessage = message;
        }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => file.Length;
        public override long Position { get => file.Position; set => file.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            if (remaining == 0) throw new InvalidDataException(limitMessage);
            int count = file.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
            remaining -= count;
            return count;
        }
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
}
