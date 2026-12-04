using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AvaFiles.Desktop;

internal static class FileActions
{
    private static DirectoryInfo Stage(string parent)
    {
        string path = Path.Combine(parent, ".ava-" + Guid.NewGuid().ToString("N"));
        return OperatingSystem.IsWindows() ? Directory.CreateDirectory(path)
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
        var stage = Stage(parent);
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
            CopyItem(directory ? new DirectoryInfo(source) : new FileInfo(source), payload, progress));
    }

    /// <summary>Across volumes, finish the staged copy before replacing the target or deleting the source.</summary>
    static void MoveFileByCopy(string source, string target, bool replace, TransferProgress? progress)
    {
        CheckTarget(source, target, replace);
        CopyThroughStage(target, false, replace, payload => CopyItem(new FileInfo(source), payload, progress));
        var file = new FileInfo(source);
        if (file.Attributes.HasFlag(FileAttributes.ReadOnly)) file.Attributes &= ~FileAttributes.ReadOnly;
        file.Delete();
    }

    /// <summary>Bytes a transfer has to copy. A move within one volume is a rename and copies nothing.</summary>
    internal static long CopySize(string source, string destination, bool move)
    {
        if (move && SameVolume(source, destination)) return 0;
        try
        {
            if (!Directory.Exists(source)) return new FileInfo(source).Length;
            return new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length);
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
    static bool SameVolume(string source, string target) => !OperatingSystem.IsWindows() ||
        string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Moves a folder to another volume. The source is deleted only after the whole copy is in place.</summary>
    internal static void MoveDirectoryByCopy(string source, string target, TransferProgress? progress = null)
    {
        CopyThroughStage(target, true, false, payload => CopyItem(new DirectoryInfo(source), payload, progress));
        var root = new DirectoryInfo(source);
        // Copied read-only files keep the attribute; clear it on the source so the delete can finish.
        foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly)) file.Attributes &= ~FileAttributes.ReadOnly;
        root.Delete(true);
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
        finally { Directory.Delete(stage.FullName, true); }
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

    /// <summary>Copies a file in chunks so the status bar can show progress and Cancel can stop it, keeping what File.Copy keeps.</summary>
    static void CopyFile(FileInfo file, string target, TransferProgress progress)
    {
        progress.Current = file.Name;
        using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            progress.Copy(input, output);
        File.SetLastWriteTimeUtc(target, file.LastWriteTimeUtc);
        if (OperatingSystem.IsWindows()) File.SetAttributes(target, file.Attributes);
        else File.SetUnixFileMode(target, file.UnixFileMode);
    }

    static string Resolve(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.Parent == null) return info.FullName;
        string physical = Path.Combine(Resolve(info.Parent.FullName), info.Name);
        return new DirectoryInfo(physical).ResolveLinkTarget(true)?.FullName ?? physical;
    }

    static void CopyItem(FileSystemInfo source, string target, TransferProgress? progress)
    {
        if (source.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Copying links is unsupported: {source.Name}");
        progress?.Token.ThrowIfCancellationRequested();
        if (source is FileInfo file)
        {
            if (progress == null) file.CopyTo(target);
            else CopyFile(file, target, progress);
            return;
        }
        Directory.CreateDirectory(target);
        foreach (var child in ((DirectoryInfo)source).EnumerateFileSystemInfos())
            CopyItem(child, Path.Combine(target, child.Name), progress);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, File.GetUnixFileMode(source.FullName));
    }
}
