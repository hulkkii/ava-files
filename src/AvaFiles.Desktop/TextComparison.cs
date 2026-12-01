using System.Text;
using AvaFiles.Core;
using DiffPlex;
using DiffPlex.Chunkers;

namespace AvaFiles.Desktop;

internal sealed record ComparisonRow(string? Left, string? Right, int? LeftNumber, int? RightNumber, bool Changed);
internal sealed record TextComparison(ComparisonRow[] Rows, int[] Hunks)
{
    internal static TextComparison Read(Entry left, Entry right, CancellationToken token) =>
        Align(ReadText(left, token), ReadText(right, token));

    static string ReadText(Entry entry, CancellationToken token)
    {
        const int limit = 1024 * 1024;
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        if (entry.IsArchiveMember)
        {
            var location = ArchiveLocation.Parse(entry.FullPath);
            using var zip = new ZipFolder(location.ArchivePath, token);
            var prefix = zip.ReadArchivePrefix(location.MemberPath, limit, token);
            if (prefix.Truncated) throw new IOException($"{entry.Name} exceeds the 1 MiB comparison limit.");
            bytes = prefix.Bytes;
        }
        else
        {
            // Opening a zero-length POSIX FIFO can block indefinitely waiting for a writer.
            if (new FileInfo(entry.FullPath).Length == 0) return string.Empty;
            using var file = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > limit) throw new IOException($"{entry.Name} exceeds the 1 MiB comparison limit.");
            bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) throw new IOException($"{entry.Name} changed during comparison. Try again.");
        }
        token.ThrowIfCancellationRequested();
        Encoding encoding = new UTF8Encoding(false, true);
        int start = 0;
        foreach (var candidate in BomEncodings)
        {
            var bom = candidate.GetPreamble();
            if (!bytes.AsSpan().StartsWith(bom)) continue;
            encoding = candidate;
            start = bom.Length;
            break;
        }
        string text;
        try { text = encoding.GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { throw new IOException($"{entry.Name} is binary or uses an unsupported text encoding."); }
        if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\f')))
            throw new IOException($"{entry.Name} contains binary data.");
        return text;
    }

    static readonly Encoding[] BomEncodings = [new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true)];

    internal static TextComparison Align(string left, string right)
    {
        left = left.ReplaceLineEndings("\n");
        right = right.ReplaceLineEndings("\n");
        if (left.Count(c => c == '\n') >= 12000 || right.Count(c => c == '\n') >= 12000)
            throw new IOException("Compare supports up to 12,000 lines per file.");
        var diff = Differ.Instance.CreateDiffs(left, right, false, false, LineChunker.Instance);
        List<ComparisonRow> rows = [];
        List<int> hunks = [];
        int a = 0, b = 0;
        void Context() => rows.Add(new(diff.PiecesOld[a], diff.PiecesNew[b], ++a, ++b, false));
        foreach (var block in diff.DiffBlocks)
        {
            while (a < block.DeleteStartA) Context();
            hunks.Add(rows.Count);
            for (int i = 0; i < Math.Max(block.DeleteCountA, block.InsertCountB); i++)
            {
                bool removed = i < block.DeleteCountA, added = i < block.InsertCountB;
                rows.Add(new(removed ? diff.PiecesOld[a] : null, added ? diff.PiecesNew[b] : null,
                    removed ? ++a : null, added ? ++b : null, true));
            }
        }
        while (a < diff.PiecesOld.Count) Context();
        return new(rows.ToArray(), hunks.ToArray());
    }
}
