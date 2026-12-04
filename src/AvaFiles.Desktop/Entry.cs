using Avalonia.Media;
using System.ComponentModel;
using System.Text.RegularExpressions;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public sealed record Entry(string FullPath, bool Folder, long Bytes, DateTime WriteTime,
    string Detail = "", int? Line = null, string? Snippet = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public GitChange? Git { get; private set; }
    public string? GitRoot { get; private set; }
    public string GitMarker { get; private set; } = "";
    public string GitHint => Git?.Description ?? "Contains changed files";

    internal bool ApplyGit(GitWorkspace? workspace)
    {
        var change = workspace?.ChangeAt(FullPath);
        string marker = change?.Code ?? (Folder && workspace?.HasChangedChildren(FullPath) == true ? "•" : "");
        string? root = change == null ? null : workspace?.Root;
        if (Git == change && GitMarker == marker && GitRoot == root) return false;
        Git = change;
        GitRoot = root;
        GitMarker = marker;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        return true;
    }

    internal static readonly Geometry FolderIcon = Geometry.Parse("M2,5 L9,5 11,7 22,7 22,10 6,10 3,18 2,18 Z M7,12 L24,12 20,20 4,20 Z");
    internal static readonly Geometry DocumentIcon = Geometry.Parse("M5,2 L14,2 20,8 20,22 5,22 Z M7,4 L7,20 18,20 18,10 13,10 13,4 Z M15,5 L15,8 18,8 Z");
    public bool IsArchiveMember => ArchiveLocation.IsArchiveLocation(FullPath);
    public string Name => IsArchiveMember ? FullPath[(FullPath.LastIndexOf('/') + 1)..] :
        Path.GetFileName(FullPath) is { Length: > 0 } name ? name : FullPath;
    public Geometry Icon => Folder ? FolderIcon : DocumentIcon;
    public IBrush Color => Folder ? Brush.Parse("#E2BC79") : Brush.Parse("#8EBFC1");
    public string FileType
    {
        get
        {
            if (Folder) return "Folder";
            string name = Name;
            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot == name.Length - 1) return "File";
            return name[(dot + 1)..].ToUpperInvariant() switch
            {
                "CS" => "C#", "JS" or "MJS" or "CJS" => "JavaScript", "TS" => "TypeScript",
                "PY" => "Python", "MD" or "MARKDOWN" => "Markdown", "TXT" => "Text",
                "JPG" or "JPEG" => "JPEG image", "PNG" => "PNG image",
                "ZIP" => "ZIP archive", "7Z" => "7-Zip archive",
                var extension => extension
            };
        }
    }
    public string Size => Folder || Bytes < 0 ? "—" : FormatBytes(Bytes);
    /// <summary>Size for the folder preview list, which leaves folders blank instead of showing a dash.</summary>
    public string PreviewSize => Folder || Bytes < 0 ? "" : FormatBytes(Bytes);
    public string Modified => WriteTime == default ? "" : WriteTime.ToString("yyyy-MM-dd HH:mm");
    /// <summary>Set on a group heading row in a grouped folder listing. Heading rows are never selected.</summary>
    public FolderSection? Section { get; init; }
    // Kept in its own class: touching a static field of Entry from a folder read would create the icons on a worker thread.
    internal static IReadOnlySet<string> CutPaths { get => CutState.Paths; set => CutState.Paths = value; }
    /// <summary>The item was cut and waits for Paste. Its row is dimmed, as in Explorer.</summary>
    public bool IsCut { get; private set; }
    public double CutOpacity => IsCut ? 0.45 : 1;
    internal void RefreshCut()
    {
        bool cut = !IsHeading && CutPaths.Contains(FullPath);
        if (cut == IsCut) return;
        IsCut = cut;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCut)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CutOpacity)));
    }
    public bool IsHeading => Section != null;
    public bool ShowsFileRow => !HasDetail && !IsHeading;
    public MatchGroup? Group { get; set; }
    public bool GroupStart { get; init; } = true;
    public bool HasLine => Line.HasValue;
    public bool IsDocumentMatch { get; init; }
    /// <summary>In a search of names and contents, the name matched. The row is listed under File names.</summary>
    public bool IsNameMatch { get; init; }
    public string Prefix { get; init; } = "";
    public string Match { get; init; } = "";
    public string Suffix { get; init; } = "";
    public bool HasDetail => Detail.Length > 0;
    /// <summary>Folder of a result relative to the search root, with a trailing separator so it reads as a path rather than a name.</summary>
    public string ParentLabel => Detail is "" or "." ? "." + Separator : Detail.EndsWith(Separator) ? Detail : Detail + Separator;
    char Separator => IsArchiveMember ? '/' : Path.DirectorySeparatorChar;
    internal static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576d:0.#} MB",
        _ => $"{bytes / 1073741824d:0.##} GB"
    };
    public static Entry Read(FileSystemInfo info)
    {
        bool directory = info.Attributes.HasFlag(FileAttributes.Directory);
        return new Entry(info.FullName, directory, directory ? -1 : ((FileInfo)info).Length, info.LastWriteTime) { IsCut = CutPaths.Contains(info.FullName) };
    }
    internal static Entry ReadResultFile(SearchHit hit, string root)
    {
        string relative = Path.GetRelativePath(root, hit.Path);
        string directory = Path.GetDirectoryName(relative) is { Length: > 0 } parent ? parent : ".";
        Entry file;
        try { file = Read(hit.IsDirectory ? new DirectoryInfo(hit.Path) : new FileInfo(hit.Path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { file = new Entry(hit.Path, hit.IsDirectory, -1, default); }
        return file with { Detail = directory };
    }

    internal Entry WithMatch(SearchHit hit, SearchOptions options, Regex? regex, bool groupStart)
    {
        string snippet = hit.Snippet ?? "";
        int start = -1, length = 0;
        if (hit.Line.HasValue)
        {
            if (regex == null)
            {
                start = snippet.IndexOf(options.Query, options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                length = options.Query.Length;
            }
            else
            {
                try
                {
                    var match = regex.Match(snippet);
                    if (match.Success) { start = match.Index; length = match.Length; }
                }
                catch (RegexMatchTimeoutException) { }
            }
        }
        return this with
        {
            Line = hit.Line,
            IsDocumentMatch = hit.IsDocumentMatch,
            IsNameMatch = hit.IsNameMatch,
            Snippet = hit.Snippet,
            GroupStart = groupStart,
            Prefix = start < 0 ? snippet : snippet[..start],
            Match = start < 0 ? "" : snippet.Substring(start, length),
            Suffix = start < 0 ? "" : snippet[(start + length)..]
        };
    }
}

/// <summary>Paths waiting to be moved by Paste after Cut. Replaced as a whole, so folder reads on workers can check it.</summary>
static class CutState
{
    internal static volatile IReadOnlySet<string> Paths = new HashSet<string>();
}
