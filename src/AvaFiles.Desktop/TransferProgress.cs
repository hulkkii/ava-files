namespace AvaFiles.Desktop;

/// <summary>Bytes copied so far by a file transfer, written by the worker and read by the status bar.</summary>
internal sealed class TransferProgress(CancellationToken token)
{
    long total, copied;
    string current = "";

    internal CancellationToken Token => token;
    internal long TotalBytes { get => Interlocked.Read(ref total); set => Interlocked.Exchange(ref total, value); }
    internal long CopiedBytes => Interlocked.Read(ref copied);
    internal string Current { get => Volatile.Read(ref current); set => Volatile.Write(ref current, value); }
    internal void Add(long bytes) => Interlocked.Add(ref copied, bytes);
    /// <summary>Runs after each copied chunk. Checks use it to slow a copy down.</summary>
    internal static Action? AfterChunk { get; set; }

    /// <summary>Copies a stream in chunks, reporting each chunk and stopping between chunks when canceled.</summary>
    internal void Copy(Stream source, Stream target)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                target.Write(buffer, 0, read);
                Add(read);
                AfterChunk?.Invoke();
            }
            token.ThrowIfCancellationRequested();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
}
