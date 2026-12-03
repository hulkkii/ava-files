using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    const int FolderPreviewItems = 200;
    Entry? folderPreviewEntry;

    const int ReadmeLimit = 32 * 1024;
    static readonly string[] ReadmeNames = ["README.md", "README.markdown", "README.txt", "README.rst", "README"];

    sealed record FolderListing(int Folders, int Files, long Bytes, IReadOnlyList<Entry> Shown,
        string? ReadmeName = null, string? ReadmeText = null, bool ReadmeTruncated = false);

    /// <summary>
    /// Previews a folder, or the top level of a ZIP file, as a summary and its first entries. Reading runs off the
    /// UI thread and stops when the selection changes, so large or network folders do not hold up arrow-key browsing.
    /// </summary>
    async Task LoadFolderPreview(Entry folder, int version)
    {
        bool zip = !folder.Folder;
        string path = zip ? new ArchiveLocation(folder.FullPath, "").ToString() : folder.FullPath;
        PreviewText.Text = zip ? "Reading ZIP…" : "Reading folder…";
        bool hidden = Hidden.IsChecked == true;
        using var request = new CancellationTokenSource();
        previewRequest = request;
        try
        {
            var summary = await Task.Run(() => ReadFolderListing(path, hidden, request.Token), request.Token);
            if (version != previewVersion) return;
            ShowFolderListing(folder, summary);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (version == previewVersion) PreviewText.Text = ex.Message;
        }
        finally { if (previewRequest == request) previewRequest = null; }
    }

    static FolderListing ReadFolderListing(string path, bool hidden, CancellationToken token)
    {
        var children = ArchiveLocation.IsArchiveLocation(path) ? ReadArchiveFolder(path, hidden, token) : ReadPhysicalFolder(path, hidden, token);
        int folders = children.Count(entry => entry.Folder);
        long bytes = children.Where(entry => !entry.Folder).Sum(entry => Math.Max(entry.Bytes, 0));
        var shown = children.OrderByDescending(entry => entry.Folder).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Take(FolderPreviewItems).ToList();
        var listing = new FolderListing(folders, children.Count - folders, bytes, shown);
        var readme = ReadmeNames.Select(name => children.FirstOrDefault(entry => !entry.Folder &&
            entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(entry => entry != null);
        if (readme == null) return listing;
        token.ThrowIfCancellationRequested();
        try
        {
            var (text, truncated, _) = readme.IsArchiveMember ? ReadArchiveTextPreview(readme.FullPath, token) : ReadReadme(readme.FullPath);
            if (text == null) return listing;
            if (text.Length > ReadmeLimit) { text = text[..ReadmeLimit]; truncated = true; }
            return listing with { ReadmeName = readme.Name, ReadmeText = text.TrimEnd(), ReadmeTruncated = truncated };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return listing; }
    }

    static (string? Text, bool Truncated, string Format) ReadReadme(string path)
    {
        using var stream = OpenPreview(path);
        int size = (int)Math.Min(ReadmeLimit, stream.Length);
        byte[] bytes = new byte[size];
        int count = stream.ReadAtLeast(bytes, size, false);
        return DecodePreviewText(bytes, count, stream.Length > count);
    }

    void ShowFolderListing(Entry folder, FolderListing summary)
    {
        static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";
        int total = summary.Folders + summary.Files;
        FolderSummary.Text = total == 0 ? (folder.Folder ? "Empty folder" : "Empty ZIP") : string.Join(" · ",
            new[] { summary.Folders > 0 ? Count(summary.Folders, "folder") : "", summary.Files > 0 ? Count(summary.Files, "file") : "" }
            .Where(part => part.Length > 0));
        var details = new List<string>();
        if (summary.Files > 0) details.Add($"{Entry.FormatBytes(summary.Bytes)} {(folder.Folder ? "in files" : "uncompressed")}");
        if (folder.Modified.Length > 0) details.Add($"Modified {folder.Modified}");
        FolderDetail.Text = string.Join(" · ", details);
        FolderDetail.IsVisible = details.Count > 0;
        FolderContents.ItemsSource = summary.Shown;
        FolderContents.IsVisible = summary.Shown.Count > 0;
        FolderMore.IsVisible = total > summary.Shown.Count;
        FolderMore.Text = $"Showing {summary.Shown.Count:N0} of {total:N0} items. Open it to see all of them.";
        ReadmeSection.IsVisible = summary.ReadmeText != null;
        ReadmeName.Text = summary.ReadmeName + (summary.ReadmeTruncated ? " · first 32 KiB" : "");
        ReadmeText.Text = summary.ReadmeText;
        folderPreviewEntry = folder;
        UpdateFolderGit();
        FolderPreview.Offset = default;
        FolderPreview.IsVisible = true;
        PreviewText.IsVisible = false;
    }

    /// <summary>Counts the Git changes under the previewed folder. Runs again when the Git status refreshes.</summary>
    void UpdateFolderGit()
    {
        var folder = folderPreviewEntry;
        int count = folder is { Folder: true, IsArchiveMember: false } && primaryGit.Snapshot is { } repo
            ? repo.Changes.Count(change => IsInside(change.Path, folder.FullPath)) : 0;
        FolderGit.IsVisible = count > 0;
        FolderGit.Text = $"{count:N0} changed {(count == 1 ? "file" : "files")} in Git";
    }

    static bool IsInside(string path, string folder) =>
        path.Length > folder.Length + 1 && path[folder.Length] is var separator &&
        (separator == Path.DirectorySeparatorChar || separator == Path.AltDirectorySeparatorChar) && path.StartsWith(folder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
