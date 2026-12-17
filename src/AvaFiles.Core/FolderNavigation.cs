namespace AvaFiles.Core;

public static class FolderNavigation
{
    public static string[] Children(string folder, bool hidden, CancellationToken token, string prefix = "", int limit = int.MaxValue)
    {
        List<string> paths = [];
        foreach (var child in new DirectoryInfo(folder).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (!child.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!hidden && HiddenItems.IsHidden(child.Name, child.Attributes)) continue;
            paths.Add(child.FullName);
            if (paths.Count == limit) break;
        }
        paths.Sort(StringComparer.OrdinalIgnoreCase);
        return paths.ToArray();
    }
}
