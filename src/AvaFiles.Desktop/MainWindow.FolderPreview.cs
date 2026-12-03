using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    const int FolderPreviewItems = 200;

    sealed record FolderListing(int Folders, int Files, long Bytes, IReadOnlyList<Entry> Shown);

    /// <summary>
    /// Previews a folder as a summary and its first entries. Reading runs off the UI thread and stops
    /// when the selection changes, so large or network folders do not hold up arrow-key browsing.
    /// </summary>
    async Task LoadFolderPreview(Entry folder, int version)
    {
        PreviewText.Text = "Reading folder…";
        bool hidden = Hidden.IsChecked == true;
        using var request = new CancellationTokenSource();
        previewRequest = request;
        try
        {
            var summary = await Task.Run(() => ReadFolderListing(folder.FullPath, hidden, request.Token), request.Token);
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
        return new(folders, children.Count - folders, bytes, shown);
    }

    void ShowFolderListing(Entry folder, FolderListing summary)
    {
        static string Count(int count, string noun) => $"{count:N0} {noun}{(count == 1 ? "" : "s")}";
        int total = summary.Folders + summary.Files;
        FolderSummary.Text = total == 0 ? "Empty folder" : string.Join(" · ",
            new[] { summary.Folders > 0 ? Count(summary.Folders, "folder") : "", summary.Files > 0 ? Count(summary.Files, "file") : "" }
            .Where(part => part.Length > 0));
        var details = new List<string>();
        if (summary.Files > 0) details.Add($"{Entry.FormatBytes(summary.Bytes)} in files");
        if (folder.Modified.Length > 0) details.Add($"Modified {folder.Modified}");
        FolderDetail.Text = string.Join(" · ", details);
        FolderDetail.IsVisible = details.Count > 0;
        FolderContents.ItemsSource = summary.Shown;
        FolderContents.IsVisible = summary.Shown.Count > 0;
        FolderMore.IsVisible = total > summary.Shown.Count;
        FolderMore.Text = $"Showing {summary.Shown.Count:N0} of {total:N0} items. Open the folder to see all of them.";
        FolderPreview.Offset = default;
        FolderPreview.IsVisible = true;
        PreviewText.IsVisible = false;
    }
}
