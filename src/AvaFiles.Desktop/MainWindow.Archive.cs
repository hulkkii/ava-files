using AvaFiles.Core;
using Avalonia.Media.Imaging;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    static string ArchiveAwareName(string path) => Sftp.IsRemote(path) ? Sftp.Parse(path).Name : ArchiveLocation.IsArchiveLocation(path)
        ? ArchiveLocation.Parse(path).Name : new DirectoryInfo(path).Name;

    static string ArchiveAwareParent(string path) => Sftp.IsRemote(path) ? Sftp.Parse(path).Parent : (ArchiveLocation.IsArchiveLocation(path)
        ? ArchiveLocation.Parse(path).ParentAddress : Path.GetDirectoryName(path)) ?? "";

    static string FolderEntryPath(string path) =>
        ArchiveLocation.IsArchiveLocation(path) && ArchiveLocation.Parse(path) is { MemberPath.Length: 0 } archive
            ? archive.ArchivePath : path;

    static string ArchiveAwareAddress(string path, string current, string home)
    {
        if (Sftp.IsRemote(path)) return Sftp.Parse(path).ToString();
        if (ArchiveLocation.IsArchiveLocation(path)) return ArchiveLocation.Parse(path).ToString();
        if (Sftp.IsRemote(current))
        {
            if (!Path.IsPathRooted(path)) return current.TrimEnd('/') + "/" + path;
            current = home;
        }
        if (path == "~") return home;
        if (ArchiveLocation.IsArchiveLocation(current) && !Path.IsPathRooted(path))
        {
            var location = ArchiveLocation.Parse(current);
            if (path == "..") return location.ParentAddress ?? current;
            var parts = location.MemberPath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "." || (part == ".." && parts.Count == 0)) continue;
                if (part == "..") parts.RemoveAt(parts.Count - 1);
                else parts.Add(part);
            }
            return (location with { MemberPath = string.Join('/', parts) }).ToString();
        }

        string physical = Path.TrimEndingDirectorySeparator(ArchiveLocation.IsArchiveLocation(current)
            ? Path.GetFullPath(path) : Path.GetFullPath(path, current));
        return ArchiveLocation.IsZipFile(physical) && File.Exists(physical)
            ? new ArchiveLocation(physical, "").ToString() : physical;
    }

    static Entry CreateArchiveEntry(ArchiveItem item, string detail = "") =>
        new(item.Location.ToString(), item.IsDirectory, item.Bytes, item.WriteTime, detail);

    static List<Entry> ReadArchiveFolder(string path, bool hidden, CancellationToken token)
    {
        var location = ArchiveLocation.Parse(path);
        using var archive = new ZipFolder(location.ArchivePath, token);
        return archive.List(location.MemberPath, hidden, token).Select(item => CreateArchiveEntry(item)).ToList();
    }

    static IEnumerable<(SearchHit Hit, ArchiveItem? ArchiveItem)> ArchiveAwareSearch(
        SearchOptions options, CancellationToken token, SearchCoverage coverage,
        IEverythingIndex? index, EverythingSearch.Coverage indexCoverage)
    {
        if (ArchiveLocation.IsArchiveLocation(options.Root))
        {
            foreach (var (hit, item) in SearchService.RunArchive(options, token, coverage))
                yield return (hit, item);
            yield break;
        }

        var root = new DirectoryInfo(options.Root);
        var target = root.Parent == null ? root : root.ResolveLinkTarget(true) ?? root;
        var actualRoot = Path.TrimEndingDirectorySeparator(target.FullName);
        var physicalOptions = options with { Root = actualRoot };
        var hits = index == null ? SearchService.Run(physicalOptions, token, coverage)
            : EverythingSearch.Run(physicalOptions, index, coverage, indexCoverage, token);
        foreach (var hit in hits)
        {
            var logicalHit = actualRoot == options.Root ? hit :
                hit with { Path = Path.Combine(options.Root, Path.GetRelativePath(actualRoot, hit.Path)) };
            yield return (logicalHit, null);
        }
    }

    static Entry ReadArchiveResult(ArchiveItem item, string root)
    {
        var scope = ArchiveLocation.Parse(root).MemberPath;
        var relative = scope.Length == 0 ? item.Location.MemberPath : item.Location.MemberPath[(scope.Length + 1)..];
        int slash = relative.LastIndexOf('/');
        return CreateArchiveEntry(item, slash < 0 ? "." : relative[..slash]);
    }

    static (string? Text, bool Truncated, string Format) ReadArchiveTextPreview(string path, CancellationToken token)
    {
        var location = ArchiveLocation.Parse(path);
        using var archive = new ZipFolder(location.ArchivePath, token);
        var (bytes, truncated) = archive.ReadArchivePrefix(location.MemberPath, PreviewLimit, token);
        return DecodePreviewText(bytes, bytes.Length, truncated);
    }

    static Bitmap ReadArchiveImage(string path, CancellationToken token)
    {
        var location = ArchiveLocation.Parse(path);
        using var archive = new ZipFolder(location.ArchivePath, token);
        var (bytes, truncated) = archive.ReadArchivePrefix(location.MemberPath, ImagePreviewLimit, token);
        if (truncated) throw new IOException("Image exceeds the 32 MiB preview limit.");
        token.ThrowIfCancellationRequested();
        return DecodePreviewImage(() => new MemoryStream(bytes, writable: false));
    }

    void OpenArchiveMemberPreview()
    {
        if (Inspector.IsVisible || Files.SelectedItem is not Entry entry) return;
        explicitPreviewPath = entry.FullPath;
        UpdateInspector();
    }

    bool ArchiveActionsBlocked(IEnumerable<Entry> entries)
    {
        if (entries.Any(entry => entry.IsRemote)) { Status.Text = "This action is unavailable for the SFTP selection."; return true; }
        if (!entries.Any(entry => entry.IsArchiveMember)) return false;
        Status.Text = "ZIP contents are read-only.";
        return true;
    }

    bool ArchiveDestinationBlocked(string path)
    {
        if (!ArchiveLocation.IsArchiveLocation(path)) return false;
        Status.Text = "ZIP contents are read-only.";
        return true;
    }
}
