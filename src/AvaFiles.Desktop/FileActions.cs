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

    internal static void Transfer(string source, string destination, bool move)
    {
        string target = Child(destination, Path.GetFileName(source));
        bool directory = File.GetAttributes(source).HasFlag(FileAttributes.Directory);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException($"An item named {Path.GetFileName(target)} already exists.");
        if (directory)
        {
            // Resolve links in both paths before checking ancestry.
            var relative = Path.GetRelativePath(Resolve(source), Resolve(destination));
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                throw new IOException("Choose a destination outside the source folder.");
        }
        if (move)
        {
            if (directory) Directory.Move(source, target);
            else File.Move(source, target);
            return;
        }
        var stage = Stage(destination);
        string payload = Path.Combine(stage.FullName, "item");
        try
        {
            CopyItem(directory ? new DirectoryInfo(source) : new FileInfo(source), payload);
            if (directory) Directory.Move(payload, target);
            else File.Move(payload, target);
        }
        finally { Directory.Delete(stage.FullName, true); }
    }

    static string Resolve(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.Parent == null) return info.FullName;
        string physical = Path.Combine(Resolve(info.Parent.FullName), info.Name);
        return new DirectoryInfo(physical).ResolveLinkTarget(true)?.FullName ?? physical;
    }

    static void CopyItem(FileSystemInfo source, string target)
    {
        if (source.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Copying links is unsupported: {source.Name}");
        if (source is FileInfo file) { file.CopyTo(target); return; }
        Directory.CreateDirectory(target);
        foreach (var child in ((DirectoryInfo)source).EnumerateFileSystemInfos())
            CopyItem(child, Path.Combine(target, child.Name));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, File.GetUnixFileMode(source.FullName));
    }
}
