using System.Security.Cryptography;
using Avalonia.Controls;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    enum EditKind { NewFolder, Rename, Move, Copy }
    sealed record FileEdit(string Source, string Target, Stamp[] Items);
    sealed record EditBatch(EditKind Kind, FileEdit[] Edits)
    {
        internal string Label => Kind == EditKind.NewFolder ? "new folder" : Kind.ToString().ToLowerInvariant();
    }

    readonly List<EditBatch> undoFiles = [], redoFiles = [];

    // Keep metadata, never file contents. Only undoing a copy can remove a tree.
    readonly record struct Stamp(string Relative, long Length, DateTime Written)
    {
        internal bool Folder => Length < 0;
    }

    static IEnumerable<Stamp> Inspect(string root, bool tree, string relative = "")
    {
        string path = relative.Length == 0 ? root : Path.Combine(root, relative);
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"Cannot undo through a link: {path}");
        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            var file = new FileInfo(path);
            yield return new(relative, file.Length, file.LastWriteTimeUtc);
            yield break;
        }
        yield return new(relative, -1, default);
        if (!tree) yield break;
        foreach (string child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            foreach (var item in Inspect(root, true, Path.Combine(relative, Path.GetFileName(child))))
                yield return item;
    }

    async Task Remember(EditKind kind, (string Source, string Target)[] paths)
    {
        if (paths.Length == 0) return;
        try
        {
            var edits = await Task.Run(() => paths.Select(p =>
                new FileEdit(p.Source, p.Target, Inspect(p.Target, kind == EditKind.Copy).ToArray())).ToArray());
            if (undoFiles.Count >= 32) undoFiles.RemoveAt(0);
            undoFiles.Add(new(kind, edits));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The operation succeeded, but its result cannot be identified safely.
            undoFiles.Clear();
        }
    }

    static void CheckEdit(EditKind kind, FileEdit edit, bool redo)
    {
        var (source, target, items) = edit;
        string from = redo ? source : target, to = redo ? target : source;
        if ((redo || kind is EditKind.Move or EditKind.Rename) && FileActions.TargetExists(to))
            throw new IOException($"Already exists: {to}");
        if (kind == EditKind.NewFolder && redo) return;
        if (kind == EditKind.Copy && clipboardPathComparer.Equals(FileActions.Resolve(Path.GetDirectoryName(source)!),
                FileActions.Resolve(Path.GetDirectoryName(target)!)))
            throw new IOException("The original and copy now share a folder.");
        bool copy = kind == EditKind.Copy;
        if (!Inspect(from, copy).SequenceEqual(items))
            throw new IOException($"Item changed: {from}");
        if (kind == EditKind.NewFolder && Directory.EnumerateFileSystemEntries(target).Any())
            throw new IOException($"Folder is no longer empty: {target}");
        if (!copy || redo) return;

        // A matching timestamp alone is not enough to discard the destination.
        if (!Inspect(source, true).SequenceEqual(items)) throw new IOException($"Original changed: {source}");
        foreach (var item in items.Where(i => !i.Folder))
        {
            string original = item.Relative == "" ? source : Path.Combine(source, item.Relative);
            string duplicate = item.Relative == "" ? target : Path.Combine(target, item.Relative);
            using var a = File.OpenRead(original);
            using var b = File.OpenRead(duplicate);
            if (!SHA256.HashData(a).SequenceEqual(SHA256.HashData(b)))
                throw new IOException($"Copy changed: {duplicate}");
        }
    }

    static void ApplyEdit(EditKind kind, FileEdit edit, bool redo)
    {
        var (source, target, items) = edit;
        string from = redo ? source : target, to = redo ? target : source;
        if (kind == EditKind.NewFolder)
        {
            if (redo) FileActions.CreateFolder(Path.GetDirectoryName(target)!, Path.GetFileName(target));
            else Directory.Delete(target);
        }
        else if (kind == EditKind.Rename)
        {
            if (items[0].Folder) Directory.Move(from, to);
            else File.Move(from, to);
        }
        else if (kind == EditKind.Move || redo)
            FileActions.Transfer(from, Path.GetDirectoryName(to)!, kind == EditKind.Move);
        else
        {
            // Never recursively delete a folder. A late arrival must survive.
            foreach (var item in items.Reverse())
            {
                string path = item.Relative == "" ? target : Path.Combine(target, item.Relative);
                if (item.Folder) Directory.Delete(path);
                else
                {
                    string original = item.Relative == "" ? source : Path.Combine(source, item.Relative);
                    var expected = item with { Relative = "" };
                    if (Inspect(original, false).Single() != expected || Inspect(path, false).Single() != expected)
                        throw new IOException($"Copy changed: {path}");
                    File.Delete(path);
                }
            }
        }
    }

    bool LocalHistoryAvailable => !Sftp.IsRemote(ActiveFolder()) && !ArchiveLocation.IsArchiveLocation(ActiveFolder());

    async void ReplayFiles(bool redo)
    {
        string action = redo ? "Redo" : "Undo";
        var history = redo ? redoFiles : undoFiles;
        var opposite = redo ? undoFiles : redoFiles;
        if (!LocalHistoryAvailable) { Status.Text = "File history is available in local folders."; return; }
        if (busy) { Status.Text = "A file operation is already running."; return; }
        if (history.Count == 0) { Status.Text = $"Nothing to {action.ToLowerInvariant()}."; return; }
        var batch = history[^1];
        var list = otherPaneActive ? OtherFiles : Files;
        bool completed = await ChangeFiles($"{action} {batch.Label}…", async () =>
        {
            int finished = 0;
            try
            {
                await Task.Run(() =>
                {
                    foreach (var edit in batch.Edits) CheckEdit(batch.Kind, edit, redo);
                    foreach (var edit in batch.Edits)
                    {
                        ApplyEdit(batch.Kind, edit, redo);
                        finished++;
                    }
                });
            }
            finally
            {
                if (finished == batch.Edits.Length) history.RemoveAt(history.Count - 1);
                else if (finished > 0) history[^1] = new(batch.Kind, batch.Edits[finished..]);
                if (finished > 0) opposite.Add(new(batch.Kind, batch.Edits[..finished]));
            }
        }, [], replay: true);
        if (!completed) return;
        string path = redo ? batch.Edits[0].Target : batch.Edits[0].Source;
        if (path.Length > 0 && list.IsKeyboardFocusWithin && RevealEntry(list, path) is { } entry)
        {
            list.SelectedItem = entry;
            FocusSelectedRow(list);
        }
        Status.Text = $"{(redo ? "Redid" : "Undid")} {batch.Label} · {Path.GetFileName(batch.Edits[0].Target)}";
    }
}
