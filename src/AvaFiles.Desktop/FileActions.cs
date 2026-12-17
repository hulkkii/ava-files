using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AvaFiles.Desktop;

internal static class FileActions
{
    /// <param name="owned">Whether only the owner may open the folder on Linux and macOS, as for partial copies.
    /// Otherwise it gets the default permissions from the umask, as a new folder should.</param>
    internal static DirectoryInfo Stage(string parent, bool owned = true)
    {
        string path = Path.Combine(parent, ".ava-" + Guid.NewGuid().ToString("N"));
        return OperatingSystem.IsWindows() || !owned ? Directory.CreateDirectory(path)
            : Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal static string[] TopLevel(IEnumerable<string> paths)
    {
        var selected = paths.Select(Path.GetFullPath).ToHashSet(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return selected.Where(path =>
        {
            for (var parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                if (selected.Contains(parent)) return false;
            return true;
        }).ToArray();
    }

    internal static string Child(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("Enter a single file or folder name.");
        return Path.Combine(parent, name);
    }

    internal static void CreateFolder(string parent, string name)
    {
        var target = Child(parent, name);
        var stage = Stage(parent, owned: false);
        try { Directory.Move(stage.FullName, target); }
        finally { if (Directory.Exists(stage.FullName)) stage.Delete(); }
    }

    internal static void Transfer(string source, string destination, bool move, bool replace = false, TransferProgress? progress = null)
    {
        string target = Child(destination, Path.GetFileName(source));
        bool directory = File.GetAttributes(source).HasFlag(FileAttributes.Directory);
        CheckTarget(source, target, replace);
        if (directory)
        {
            // Resolve links in both paths before checking ancestry.
            var relative = Path.GetRelativePath(Resolve(source), Resolve(destination));
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                throw new IOException("Choose a destination outside the source folder.");
        }
        if (move)
        {
            if (directory) MoveDirectory(source, target, progress);
            // File.Move copies across volumes on its own, without progress or a way to stop it.
            else if (!SameVolume(source, target)) MoveFileByCopy(source, target, replace, progress);
            else if (!replace || !File.Exists(target)) File.Move(source, target);
            else if (!TryRenameReplacing(source, target)) MoveFileByCopy(source, target, true, progress);
            return;
        }
        CopyThroughStage(target, directory, replace, payload =>
            CopyItem(directory ? new DirectoryInfo(source) : new FileInfo(source), payload, progress, null));
    }

    /// <summary>Across volumes, finish the staged copy before replacing the target or deleting the source.</summary>
    internal static void MoveFileByCopy(string source, string target, bool replace, TransferProgress? progress)
    {
        CheckTarget(source, target, replace);
        var file = new FileInfo(source);
        var state = (file.Length, file.LastWriteTimeUtc);
        CopyThroughStage(target, false, replace, payload => CopyItem(file, payload, progress, null));
        if (!RemoveIfUnchanged(file, state))
            throw new IOException($"Copied to {target}, but {source} changed during the move and was kept.");
    }

    static bool RemoveIfUnchanged(FileInfo file, (long Length, DateTime Written) state)
    {
        file.Refresh();
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            state != (file.Length, file.LastWriteTimeUtc)) return false;
        if (file.Attributes.HasFlag(FileAttributes.ReadOnly)) file.Attributes &= ~FileAttributes.ReadOnly;
        file.Delete();
        return true;
    }

    /// <summary>Bytes a transfer has to copy. A move within one volume is a rename and copies nothing.</summary>
    internal static long CopySize(string source, string destination, bool move, CancellationToken token)
    {
        if (move && SameVolume(source, destination)) return 0;
        try
        {
            if (!Directory.Exists(source)) return new FileInfo(source).Length;
            long total = 0;
            foreach (var file in new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                token.ThrowIfCancellationRequested();
                total += file.Length;
            }
            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    static void MoveDirectory(string source, string target, TransferProgress? progress)
    {
        if (SameVolume(source, target))
        {
            // A mount point can still put the target on another device; then copy instead.
            try { Directory.Move(source, target); return; }
            catch (IOException ex) when (ex.HResult is 18 or unchecked((int)0x80070011)) { }
        }
        MoveDirectoryByCopy(source, target, progress);
    }

    // Directory.Move rejects different drive letters before asking Windows.
    static bool SameVolume(string source, string target) => Volume(source) is { } volume &&
        string.Equals(volume, Volume(target), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static string? Volume(string path)
    {
        path = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(path);
        try
        {
            // Match whole path components so /mnt/data does not also match /mnt/database.
            return DriveInfo.GetDrives().Select(drive => Path.TrimEndingDirectorySeparator(drive.Name))
                .Where(mount => mount == "/" || path == mount || path.StartsWith(mount + "/", StringComparison.Ordinal))
                .MaxBy(mount => mount.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Moves a folder to another volume. The source is removed only after the whole copy is in place, and only the files
    /// that were copied and have not changed since. Anything written during the move stays in the source and is reported.
    /// </summary>
    internal static void MoveDirectoryByCopy(string source, string target, TransferProgress? progress = null)
    {
        var copied = new Dictionary<string, (long Length, DateTime Written)>(StringComparer.Ordinal);
        CopyThroughStage(target, true, false, payload => CopyItem(new DirectoryInfo(source), payload, progress, copied));
        int left = RemoveCopied(new DirectoryInfo(source), copied);
        if (left > 0)
            throw new IOException($"Moved to {target}, but {left} {(left == 1 ? "item" : "items")} changed during the move and stayed in {source}.");
    }

    static int RemoveCopied(DirectoryInfo folder, Dictionary<string, (long Length, DateTime Written)> copied)
    {
        int left = 0;
        foreach (var child in folder.EnumerateFileSystemInfos())
        {
            if (child is DirectoryInfo directory && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                left += RemoveCopied(directory, copied);
                continue;
            }
            if (child is not FileInfo file || !copied.TryGetValue(file.FullName, out var state) || !RemoveIfUnchanged(file, state))
                left++;
        }
        if (left == 0)
        {
            try { folder.Delete(); }
            catch (IOException) { left++; } // An item appeared after the scan.
        }
        return left;
    }

    internal static void CopyStream(string target, Func<Stream> openSource, bool replace, TransferProgress? progress = null)
    {
        CheckTarget(null, target, replace);
        CopyThroughStage(target, false, replace, payload =>
        {
            using var source = openSource();
            using var output = File.Create(payload);
            if (progress == null) source.CopyTo(output);
            else { progress.Current = Path.GetFileName(target); progress.Copy(source, output); }
        });
    }

    internal static bool TargetExists(string target) => File.Exists(target) || Directory.Exists(target);

    internal static string? ReplacementBlocked(string? source, string target)
    {
        var attributes = File.GetAttributes(target);
        if (attributes.HasFlag(FileAttributes.Directory))
            return "A folder with this name is already in the destination.";
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            return "The destination item is a link.";
        if (source == null) return null;

        var sourceAttributes = File.GetAttributes(source);
        if (sourceAttributes.HasFlag(FileAttributes.Directory) || sourceAttributes.HasFlag(FileAttributes.ReparsePoint))
            return "Replace is available for regular files.";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var sourcePath = Path.Combine(Resolve(Path.GetDirectoryName(source)!), Path.GetFileName(source));
        var targetPath = Path.Combine(Resolve(Path.GetDirectoryName(target)!), Path.GetFileName(target));
        return string.Equals(sourcePath, targetPath, comparison) ? "This file is already in the destination folder." : null;
    }

    static void CheckTarget(string? source, string target, bool replace)
    {
        if (!TargetExists(target)) return;
        if (!replace)
            throw new IOException($"An item named {Path.GetFileName(target)} already exists.");
        if (ReplacementBlocked(source, target) is { } reason)
            throw new IOException(reason);
    }

    static void CopyThroughStage(string target, bool directory, bool replace, Action<string> write)
    {
        var stage = Stage(Path.GetDirectoryName(target)!);
        string payload = Path.Combine(stage.FullName, "item");
        try
        {
            write(payload);
            if (directory) Directory.Move(payload, target);
            else File.Move(payload, target, replace);
        }
        finally { RemoveStage(stage); }
    }

    /// <summary>Deletes a staging folder, including copied read-only files and locked-down folders. A failure here never hides the original error.</summary>
    internal static void RemoveStage(DirectoryInfo stage)
    {
        try
        {
            MakeRemovable(stage);
            stage.Delete(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void MakeRemovable(DirectoryInfo folder)
    {
        if (!OperatingSystem.IsWindows())
            folder.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (var child in folder.EnumerateFileSystemInfos())
        {
            if (child is DirectoryInfo directory && !child.Attributes.HasFlag(FileAttributes.ReparsePoint)) MakeRemovable(directory);
            else if (child.Attributes.HasFlag(FileAttributes.ReadOnly)) child.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    static bool TryRenameReplacing(string source, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint replaceExisting = 1;
            const int notSameDevice = 17;
            if (MoveFileExW(ExtendedWindowsPath(source), ExtendedWindowsPath(target), replaceExisting)) return true;
            int error = Marshal.GetLastPInvokeError();
            if (error == notSameDevice) return false;
            var failure = new Win32Exception(error);
            throw new IOException(failure.Message, failure);
        }

        const int crossDevice = 18; // EXDEV on Linux and macOS.
        try { File.Replace(source, target, null); return true; }
        catch (IOException ex) when (ex.HResult == crossDevice) { return false; }
    }

    static string ExtendedWindowsPath(string path)
    {
        if (path.Length < 260 || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MoveFileExW(string source, string target, uint flags);

    /// <summary>
    /// Copies a file with the platform copy, which keeps alternate streams, resource forks and metadata.
    /// On Windows, CopyFileEx reports progress and stops when canceled; elsewhere progress advances per file.
    /// </summary>
    static void CopyFile(FileInfo file, string target, TransferProgress progress)
    {
        progress.Current = file.Name;
        progress.Token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            // Copied in chunks, like CopyFileEx on Windows, so a large file reports progress and stops when canceled.
            var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            try
            {
                using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
                using (output)
                    progress.Copy(input, output);
                File.SetUnixFileMode(target, File.GetUnixFileMode(file.FullName));
                File.SetLastWriteTimeUtc(target, file.LastWriteTimeUtc);
            }
            catch
            {
                output.Dispose();
                try { File.Delete(target); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                throw;
            }
            return;
        }
        long reported = 0;
        int cancel = 0;
        CopyProgressRoutine routine = (_, transferred, _, _, _, _, _, _, _) =>
        {
            progress.Add(transferred - reported);
            reported = transferred;
            TransferProgress.AfterChunk?.Invoke();
            return progress.Token.IsCancellationRequested ? 1u : 0u; // PROGRESS_CANCEL : PROGRESS_CONTINUE
        };
        const uint failIfExists = 1;
        bool copied = CopyFileExW(ExtendedWindowsPath(file.FullName), ExtendedWindowsPath(target), routine, 0, ref cancel, failIfExists);
        int error = Marshal.GetLastPInvokeError();
        GC.KeepAlive(routine);
        if (copied) return;
        const int requestAborted = 1235;
        if (error == requestAborted || progress.Token.IsCancellationRequested) throw new OperationCanceledException(progress.Token);
        var failure = new Win32Exception(error);
        throw new IOException(failure.Message, failure);
    }

    delegate uint CopyProgressRoutine(long totalSize, long transferred, long streamSize, long streamTransferred,
        uint streamNumber, uint reason, nint sourceFile, nint targetFile, nint data);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CopyFileExW(string source, string target, CopyProgressRoutine progress, nint data, ref int cancel, uint flags);

    internal static string Resolve(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.Parent == null) return info.FullName;
        string physical = Path.Combine(Resolve(info.Parent.FullName), info.Name);
        return new DirectoryInfo(physical).ResolveLinkTarget(true)?.FullName ?? physical;
    }

    /// <param name="copied">Records each copied file's length and time as read before its copy, for a move to check before deleting.</param>
    static void CopyItem(FileSystemInfo source, string target, TransferProgress? progress, Dictionary<string, (long, DateTime)>? copied)
    {
        if (source.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Copying links is unsupported: {source.Name}");
        progress?.Token.ThrowIfCancellationRequested();
        if (source is FileInfo file)
        {
            copied?.Add(file.FullName, (file.Length, file.LastWriteTimeUtc));
            if (progress == null) file.CopyTo(target);
            else CopyFile(file, target, progress);
            return;
        }
        // Inside the private stage every folder is new. An existing one means two names differ only by letter case here.
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException($"{source.FullName} differs from another item only by letter case, and this destination cannot hold both.");
        Directory.CreateDirectory(target);
        foreach (var child in ((DirectoryInfo)source).EnumerateFileSystemInfos())
            CopyItem(child, Path.Combine(target, child.Name), progress, copied);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, File.GetUnixFileMode(source.FullName));
    }
}
