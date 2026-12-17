using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    /// <summary>Uses the Windows copy engine for transfers of local paths. Checks turn it off to exercise the in-app transfer.</summary>
    internal static bool UseWindowsFileOperations { get; set; } = true;

    CancellationTokenSource? transferCancel;
    Task transferTask = Task.CompletedTask;
    bool windowsTransferRunning, closingAfterTransfer;

    /// <summary>
    /// Copies or moves items into a folder for Paste, drops, Move to, and the split-pane commands.
    /// On Windows, local paths go to the Windows copy engine, which shows its own progress and conflict dialogs.
    /// Otherwise each existing target asks to skip or replace, and the status bar shows progress with Cancel.
    /// Items with a source path run only while that path is still in <paramref name="sources"/>.
    /// </summary>
    async Task TransferInto(string folder, IReadOnlyList<(string? Source, IStorageFile? File, string Target)> transfers,
        HashSet<string> sources, bool move, bool refocusOther, string action, string? done, Action<string>? moved)
    {
        // Claim the single transfer slot before touching shared state, so a rejected second transfer cannot clear the first one's.
        if (busy) { Status.Text = "A file operation is already running."; return; }
        if (UseWindowsFileOperations && OperatingSystem.IsWindows() && transfers.All(t => t.Source != null) &&
            TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
        {
            await TransferWithWindows(folder, transfers, sources, move, refocusOther, action, done, moved, handle.Handle);
            return;
        }
        List<(string Source, string Target)> recorded = [];
        bool replaced = false;
        int skipped = 0, finished = 0, count = 0;
        bool canceled = false;
        PasteChoice? remainingChoice = null;
        using var cancel = new CancellationTokenSource();
        var progress = new TransferProgress(cancel.Token);
        var pending = transfers.Where(t => t.Source == null || sources.Contains(t.Source)).ToArray();
        count = pending.Length;
        var task = ChangeFiles(move ? "Moving…" : "Copying…", async () =>
        {
            try { progress.TotalBytes = await MeasureTransfer(pending, folder, move, cancel.Token); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { canceled = true; return; }
            foreach (var (source, file, target) in transfers)
            {
                // A rename within one volume never reaches a copy, so check before each item.
                if (cancel.IsCancellationRequested) { canceled = true; break; }
                if (source != null && !sources.Remove(source)) continue;
                try
                {
                    var conflict = await Task.Run(() => PasteItem(source, file, target, move, replace: false, progress));
                    if (conflict != null)
                    {
                        var choice = remainingChoice;
                        if (choice == null || (choice == PasteChoice.Replace && conflict.BlockedReason != null))
                        {
                            var decision = await PromptPasteConflict(conflict);
                            choice = decision.Choice;
                            if (decision.ApplyToAll) remainingChoice = choice;
                        }
                        if (choice == PasteChoice.Cancel) { canceled = true; break; }
                        if (choice == PasteChoice.Skip) { skipped++; continue; }
                        if (cancel.IsCancellationRequested) { canceled = true; break; }
                        await Task.Run(() => PasteItem(source, file, target, move, replace: true, progress));
                        replaced = true;
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { canceled = true; break; }
                if (source != null) recorded.Add((source, target));
                finished++;
                if (move) moved?.Invoke(source!);
            }
            if (replaced || recorded.Count != finished) undoFiles.Clear();
            else await Remember(move ? EditKind.Move : EditKind.Copy, recorded.ToArray());
        }, pending.Select(t => t.Source).OfType<string>().ToArray());
        transferCancel = cancel;
        transferTask = task;
        var started = Stopwatch.StartNew();
        async Task Report()
        {
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(200));
                if (!task.IsCompleted) ShowTransferProgress(progress, move, finished, count, started.Elapsed);
            }
        }
        var reporting = Report();
        bool completed;
        try { completed = await task; }
        finally
        {
            await reporting;
            transferCancel = null;
            TransferPanel.IsVisible = false;
        }
        if (refocusOther && OtherReady && otherFolder == folder && FocusManager?.GetFocusedElement() is (null or Window))
            OtherFiles.Focus();
        if (completed && canceled) Status.Text = finished > 0 ? $"{action} canceled after {finished} of {count} items." : $"{action} canceled.";
        else if (completed && skipped > 0) Status.Text = $"Skipped {skipped} {(skipped == 1 ? "item" : "items")}.";
        else if (completed && done != null) Status.Text = done;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    async Task TransferWithWindows(string folder, IReadOnlyList<(string? Source, IStorageFile? File, string Target)> transfers,
        HashSet<string> sources, bool move, bool refocusOther, string action, string? done, Action<string>? moved, nint owner)
    {
        var paths = transfers.Select(t => t.Source!).Where(sources.Remove).ToArray();
        if (paths.Length == 0) return;
        bool aborted = false;
        windowsTransferRunning = true;
        bool completed;
        try
        {
            completed = await ChangeFiles(move ? "Moving… Windows shows progress for long transfers." : "Copying… Windows shows progress for long transfers.",
                async () =>
                {
                    // Explorer can merge, replace or generate new names in a conflict dialog.
                    // Only record unambiguous transfers into previously vacant names.
                    var pairs = paths.Select(p => (Source: p, Target: Path.Combine(folder, Path.GetFileName(p)))).ToArray();
                    bool fresh = await Task.Run(() => pairs.Select(p => p.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() == pairs.Length &&
                        pairs.All(p => !FileActions.TargetExists(p.Target)));
                    aborted = await WindowsFileOperation.RunAsync(paths, folder, move, owner);
                    if (fresh && !aborted && await Task.Run(() => pairs.All(p => FileActions.TargetExists(p.Target) &&
                        (!move || !FileActions.TargetExists(p.Source)))))
                        await Remember(move ? EditKind.Move : EditKind.Copy, pairs);
                    else undoFiles.Clear();
                }, paths);
        }
        finally { windowsTransferRunning = false; }
        if (move && moved != null)
            foreach (var path in paths.Where(path => !File.Exists(path) && !Directory.Exists(path))) moved(path);
        if (refocusOther && OtherReady && otherFolder == folder && FocusManager?.GetFocusedElement() is (null or Window))
            OtherFiles.Focus();
        if (completed && aborted) Status.Text = $"{action} canceled.";
        else if (completed && done != null) Status.Text = done;
    }

    static async Task<long> MeasureTransfer(IEnumerable<(string? Source, IStorageFile? File, string Target)> transfers, string folder,
        bool move, CancellationToken token)
    {
        long total = 0;
        foreach (var (source, file, _) in transfers)
        {
            token.ThrowIfCancellationRequested();
            if (source != null) total += await Task.Run(() => FileActions.CopySize(source, folder, move, token), token);
            else
            {
                try { total += (long)((await file!.GetBasicPropertiesAsync()).Size ?? 0); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        return total;
    }

    static PasteConflict? PasteItem(string? source, IStorageFile? file, string target, bool move, bool replace, TransferProgress progress)
    {
        if (!replace && FileActions.TargetExists(target))
            return new(target, FileActions.ReplacementBlocked(source, target));
        if (source != null) FileActions.Transfer(source, Path.GetDirectoryName(target)!, move, replace, progress);
        else ClipboardFiles.CopyStream(file!, target, replace, progress);
        return null;
    }

    /// <summary>Transfers the top-level items of a selection, for Move to and the split-pane commands.</summary>
    Task TransferPaths(IEnumerable<string> paths, string destination, bool move, bool refocusOther, string action)
    {
        var top = FileActions.TopLevel(paths);
        var transfers = top.Select(path => ((string?)path, (IStorageFile?)null, FileActions.Child(destination, Path.GetFileName(path)))).ToList();
        var sources = top.ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return TransferInto(destination, transfers, sources, move, refocusOther, action, done: null, moved: null);
    }

    void ShowTransferProgress(TransferProgress progress, bool move, int finished, int count, TimeSpan elapsed)
    {
        if (transferCancel == null || elapsed < TimeSpan.FromMilliseconds(500)) return;
        TransferPanel.IsVisible = true;
        long total = progress.TotalBytes, copied = total > 0 ? Math.Min(progress.CopiedBytes, total) : progress.CopiedBytes;
        TransferBar.IsIndeterminate = total == 0;
        TransferBar.Value = total == 0 ? 0 : (double)copied / total;
        string items = count > 1 ? $" · item {Math.Min(finished + 1, count)} of {count}" : "";
        string bytes = total > 0 ? $" · {Entry.FormatBytes(copied)} of {Entry.FormatBytes(total)}" : "";
        string percent = total > 0 ? $" · {Math.Floor(TransferBar.Value * 100)}%" : "";
        string speed = copied > 0 ? $" · {Entry.FormatBytes((long)(copied / elapsed.TotalSeconds))}/s" : "";
        string left = "";
        if (total > copied && copied > 0 && elapsed > TimeSpan.FromSeconds(2))
        {
            var remaining = TimeSpan.FromSeconds((total - copied) / (copied / elapsed.TotalSeconds));
            left = remaining.TotalMinutes >= 1.5 ? $" · {Math.Round(remaining.TotalMinutes)} min left" : $" · {Math.Max(1, (int)remaining.TotalSeconds)} s left";
        }
        string current = progress.Current is { Length: > 0 } name ? $" · {name}" : "";
        Status.Text = $"{(move ? "Moving" : "Copying")}{items}{percent}{speed}{left}{bytes}{current}";
    }

    void CancelTransfer(object? sender, RoutedEventArgs e) => CancelTransfer();

    bool CancelTransfer()
    {
        if (transferCancel is not { IsCancellationRequested: false } cancel) return false;
        cancel.Cancel();
        Status.Text = "Canceling…";
        return true;
    }

    /// <summary>Closing during a transfer asks first, then stops the transfer and removes its partial copy.</summary>
    async void ClosingDuringTransfer(object? sender, WindowClosingEventArgs e)
    {
        if (closingAfterTransfer) return;
        if (windowsTransferRunning)
        {
            e.Cancel = true;
            Status.Text = "Finish or cancel the transfer in the Windows progress window, then close Ava Files.";
            return;
        }
        if (transferCancel == null) return;
        e.Cancel = true;
        if (await Prompt("Transfer in progress", "A copy or move is still running. Stop it and close Ava Files? The partial copy is removed.", null, "Stop and close") == null)
            return;
        CancelTransfer();
        try { await transferTask; } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        closingAfterTransfer = true;
        Close();
    }
}
